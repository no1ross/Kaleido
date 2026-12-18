using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kaleido.Transport.Client.Calls;
using Kaleido.Transport.Client.Configuration;
using Kaleido.Transport.Client.Registration;
using Kaleido.Process.Client;

using Kaleido.Registry.Client;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kaleido.Hosting.AspNet.FunctionalTests.CallerCredentials;

public sealed class HandlerAndSourceCallFunctionalTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AStepHandlersCall_CarriesTheCallersToken_ByDefault()
    {
        await using var host = await RelayHost.StartAsync(exchange: false);
        var token = TestTokenIssuer.User("bob", ["radiology"]);

        var status = await host.ExecuteStepAsync(token);

        Assert.Equal(HttpStatusCode.OK, status);
        var sent = host.SingleCall();
        Assert.Equal(KaleidoCallPurpose.OnBehalfOfCaller, sent.Purpose);
        Assert.Equal(0, string.CompareOrdinal("Bearer " + token, sent.Authorization));
    }

    [Fact]
    public async Task ADelegatedSourcesCall_CarriesTheCallersToken_ByDefault()
    {
        await using var host = await RelayHost.StartAsync(exchange: false);
        var token = TestTokenIssuer.User("bob");

        var status = await host.QuerySourceAsync(token);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, string.CompareOrdinal("Bearer " + token, host.SingleCall().Authorization));
    }

    [Fact]
    public async Task Exchange_AStepHandlersCall_CarriesTheTokenExchangedForTheCaller()
    {
        await using var host = await RelayHost.StartAsync(exchange: true);
        var incoming = TestTokenIssuer.User("bob", tokenId: Guid.NewGuid().ToString("N"));

        var status = await host.ExecuteStepAsync(incoming);

        Assert.Equal(HttpStatusCode.OK, status);
        var sent = host.SingleCall();
        Assert.Equal(KaleidoCallPurpose.OnBehalfOfCaller, sent.Purpose);
        Assert.NotEqual(0, string.CompareOrdinal("Bearer " + incoming, sent.Authorization));
        Assert.True(sent.Authorization?.StartsWith("Bearer ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AForwardedCallerCredential_DoesNotLeakIntoLogsOutboxOrActivities()
    {
        using var capture = new CredentialLeakCapture();
        await using var host = await RelayHost.StartAsync(exchange: false, capture);
        var token = TestTokenIssuer.User("bob", tokenId: Guid.NewGuid().ToString("N"));
        capture.ClearStartupTelemetry();

        var status = await host.ExecuteStepAsync(token);

        Assert.Equal(HttpStatusCode.OK, status);
        var sent = host.SingleCall();
        Assert.Equal(KaleidoCallPurpose.OnBehalfOfCaller, sent.Purpose);
        Assert.Equal("bob", sent.CallerName);
        Assert.Equal(0, string.CompareOrdinal("Bearer " + token, sent.Authorization));
        Assert.Contains(capture.OutboxEvents, entry => entry.ServiceName == "relay");
        Assert.NotEmpty(capture.LogMessages);
        Assert.Contains(capture.Activities, activity => activity.StartsWith("Kaleido", StringComparison.Ordinal));
        foreach (var message in capture.LogMessages)
        {
            Assert.DoesNotContain(token, message, StringComparison.Ordinal);
        }

        foreach (var @event in capture.OutboxEvents)
        {
            Assert.DoesNotContain(token, JsonSerializer.Serialize(@event), StringComparison.Ordinal);
        }

        foreach (var activity in capture.Activities)
        {
            Assert.DoesNotContain(token, activity, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AForwardedCallerChain_IsRecordedAtTheTrustedDownstreamAndInEvents()
    {
        using var capture = new CredentialLeakCapture();
        await using var host = await RelayHost.StartAsync(exchange: false, capture);
        var token = TestTokenIssuer.User("bob", app: "pega");

        Assert.Equal(HttpStatusCode.OK, await host.ExecuteStepAsync(token));

        var outgoing = Assert.IsType<string>(host.SingleCall().CallerChain);
        Assert.Equal(["pega", "relay"], Assert.IsType<string[]>(JsonSerializer.Deserialize<string[]>(outgoing)));
        Assert.Contains(capture.DownstreamChains, chain => chain.SequenceEqual(["pega", "relay"]));
        Assert.Contains(capture.OutboxEvents, entry =>
        {
            using var json = JsonDocument.Parse(entry.Payload);
            return entry.ServiceName == "relay" && json.RootElement.GetProperty("context")
                .GetProperty("callerChain").EnumerateArray().Select(part => part.GetString()).SequenceEqual(["pega"]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnonymousCaller_StaysAnonymous_InAStepHandlersCall(bool exchange)
    {
        await using var host = await RelayHost.StartAsync(exchange);

        var status = await host.ExecuteStepAsync(token: null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(host.SingleCall().Authorization);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentCallers_EachCallCarriesItsOwnCaller(bool exchange)
    {
        await using var host = await RelayHost.StartAsync(exchange);
        var callers = Enumerable.Range(0, 16).Select(index =>
            (Name: $"user{index}", Token: TestTokenIssuer.User($"user{index}", tokenId: Guid.NewGuid().ToString("N")))).ToArray();

        var statuses = await Task.WhenAll(callers.Select(caller => host.ExecuteStepAsync(caller.Token)));

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.OK, status));
        var sent = host.Wire.Sent.ToArray();
        Assert.Equal(callers.Length, sent.Length);
        foreach (var caller in callers)
        {
            Assert.Equal(1, sent.Count(call => call.CallerName == caller.Name));
            var outgoing = sent.Single(call => call.CallerName == caller.Name);
            if (exchange)
            {
                Assert.NotEqual(0, string.CompareOrdinal("Bearer " + caller.Token, outgoing.Authorization));
                Assert.True(outgoing.Authorization?.StartsWith("Bearer ", StringComparison.Ordinal));
            }
            else
            {
                Assert.Equal(0, string.CompareOrdinal("Bearer " + caller.Token, outgoing.Authorization));
            }
        }
    }

    private sealed class RelayHost(WebApplication authority, WebApplication downstream, WebApplication relay, CaptureProcessHandler wire) : IAsyncDisposable
    {
        public CaptureProcessHandler Wire { get; } = wire;

        public (KaleidoCallPurpose Purpose, string? CallerName, string? Authorization, string? CallerChain) SingleCall()
        {
            var sent = Wire.Sent.ToArray();
            Assert.InRange(sent.Length, 1, 1);
            return sent[0];
        }

        public static async Task<RelayHost> StartAsync(bool exchange, CredentialLeakCapture? capture = null)
        {
            var authority = await StartAuthorityAsync(capture);
            var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var downstream = await StartDownstreamAsync(authority, registered, capture);
            await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
            var wire = new CaptureProcessHandler { InnerHandler = downstream.GetTestServer().CreateHandler() };
            var relay = await StartRelayAsync(authority, wire, exchange, capture);
            await WaitUntilReadyAsync(relay);
            return new RelayHost(authority, downstream, relay, wire);
        }

        public Task<HttpStatusCode> ExecuteStepAsync(string? token) =>
            PostAsync("/processes/steps/relaystep", new { processStep = new { } }, token);

        public Task<HttpStatusCode> QuerySourceAsync(string? token) =>
            PostAsync("/queryable/delegatedrecordsource/query", new { query = new { } }, token);

        private async Task<HttpStatusCode> PostAsync(string url, object body, string? token)
        {
            using var client = relay.GetTestClient();
            client.BaseAddress = new Uri("https://localhost/");
            if (token is not null)
            {
                client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(token);
            }

            using var response = await client.PostAsJsonAsync(url, body, KaleidoJsonOptions.Options, Cancel);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            await relay.StopAsync(CancellationToken.None);
            await relay.DisposeAsync();
            await downstream.StopAsync(CancellationToken.None);
            await downstream.DisposeAsync();
            await authority.StopAsync(CancellationToken.None);
            await authority.DisposeAsync();
        }
    }

    private static async Task<WebApplication> StartAuthorityAsync(CredentialLeakCapture? capture)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (capture is not null)
        {
            builder.Logging.AddProvider(capture.LoggerProvider);
        }
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(HandlerAndSourceCallFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddControlRegistry()
            .AddInMemoryRegistryStore()
            .AddRegistryHttpServer();
        var app = builder.Build();
        app.MapKaleido().MapCentralRegistry();
        await app.StartAsync(Cancel);
        return app;
    }

    private static async Task<WebApplication> StartDownstreamAsync(WebApplication authority, TaskCompletionSource registered, CredentialLeakCapture? capture)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (capture is not null)
        {
            builder.Logging.AddProvider(capture.LoggerProvider);
        }
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:Client:BaseUrl"] = "https://localhost/" });
        builder.Services.AddTestJwtBearer();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "downstream",
            ServiceVersion = "1",
            Assemblies = [typeof(HandlerAndSourceCallFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(DownstreamStep) || type == typeof(DownstreamHandler),
        })
            .AddEventing()
            .AddProcess()
            .AddInMemoryProviders()
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddProcessHttpServer()
            .AddProcessHttpBindings()
            .AddRegistryHttpParticipation();
        capture?.DecorateOutbox(builder.Services);

        builder.Services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new RegistrationHandler(registered)
            {
                InnerHandler = authority.GetTestServer().CreateHandler(),
            }));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        if (capture is not null)
        {
            app.Use(async (context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                await next();
                capture.DownstreamChains.Enqueue(context.RequestServices
                    .GetRequiredService<Kaleido.Observability.IKaleidoCorrelationContextAccessor>().Current.CallerChain.ToArray());
            });
        }

        app.MapKaleido().MapProcess();
        await app.StartAsync(Cancel);
        return app;
    }

    private static async Task<WebApplication> StartRelayAsync(WebApplication authority, CaptureProcessHandler wire, bool exchange, CredentialLeakCapture? capture)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (capture is not null)
        {
            builder.Logging.AddProvider(capture.LoggerProvider);
        }
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:Client:BaseUrl"] = "https://localhost/" });
        builder.Services.AddTestJwtBearer();
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "relay",
            ServiceVersion = "1",
            Assemblies = [typeof(HandlerAndSourceCallFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(RelayStep) || type == typeof(RelayHandler) || type == typeof(DelegatedRecordSource),
        })
            .AddEventing()
            .AddProcess()
            .AddQueryable()
            .AddInMemoryProviders()
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddProcessHttpServer()
            .AddProcessHttpBindings()
            .AddQueryableHttpBindings();
        capture?.DecorateOutbox(builder.Services);

        if (exchange)
        {
            kaleido.AddKaleidoClientHandler<SignedExchangeHandler>();
        }

        kaleido.AddRegistryHttpParticipation(new KaleidoClientOptions
        {
            OnBehalfOfCalls = exchange ? KaleidoOnBehalfOfCalls.Exchange : KaleidoOnBehalfOfCalls.Forward,
        }).AddProcessHttpClient();
        builder.Services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = authority.GetTestServer().CreateHandler()));
        builder.Services.Configure<HttpClientFactoryOptions>("kaleido-process", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = wire));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleido().MapProcess().MapQueryable();
        await app.StartAsync(Cancel);
        return app;
    }

    private static async Task WaitUntilReadyAsync(WebApplication relay)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var health = relay.Services.GetRequiredService<HealthCheckService>();
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var report = await health.CheckHealthAsync(check => check.Name == "kaleido-registration", timeout.Token);
            if (report.Status == HealthStatus.Healthy)
            {
                return;
            }

            await Task.Yield();
        }
    }

    private sealed class CredentialLeakCapture : IDisposable
    {
        private readonly ActivityListener listener;

        public ConcurrentQueue<string> LogMessages { get; } = new();
        public ConcurrentQueue<KaleidoOutboxEvent> OutboxEvents { get; } = new();
        public ConcurrentQueue<string> Activities { get; } = new();
        public ConcurrentQueue<string[]> DownstreamChains { get; } = new();
        public ILoggerProvider LoggerProvider { get; }

        public CredentialLeakCapture()
        {
            LoggerProvider = new CaptureLoggerProvider(LogMessages);
            listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => Activities.Enqueue(string.Join(" | ",
                    new[] { activity.Source.Name, activity.OperationName, activity.DisplayName, activity.StatusDescription, activity.Id }
                        .Concat(activity.TagObjects.Select(tag => $"{tag.Key}={JsonSerializer.Serialize(tag.Value)}"))
                        .Concat(activity.Baggage.Select(item => $"{item.Key}={item.Value}"))
                        .Concat(activity.Events.SelectMany(item => new[] { item.Name }.Concat(item.Tags.Select(tag => $"{tag.Key}={JsonSerializer.Serialize(tag.Value)}"))))
                        .Concat(activity.Links.SelectMany(link => link.Tags?.Select(tag => $"{tag.Key}={JsonSerializer.Serialize(tag.Value)}") ?? [])))),
            };
            ActivitySource.AddActivityListener(listener);
        }

        public void ClearStartupTelemetry()
        {
            Activities.Clear();
            LogMessages.Clear();
            OutboxEvents.Clear();
        }

        public void DecorateOutbox(IServiceCollection services)
        {
            var registration = services.Last(service => service.ServiceType == typeof(IKaleidoOutboxStore));
            var implementation = registration.ImplementationType ?? throw new InvalidOperationException("Expected the in-memory outbox provider.");
            services.Remove(registration);
            services.AddSingleton<IKaleidoOutboxStore>(provider =>
                new CaptureOutboxStore((IKaleidoOutboxStore)ActivatorUtilities.CreateInstance(provider, implementation), OutboxEvents));
        }

        public void Dispose() => listener.Dispose();
    }

    private sealed class CaptureOutboxStore(IKaleidoOutboxStore inner, ConcurrentQueue<KaleidoOutboxEvent> events) : IKaleidoOutboxStore
    {
        public async Task AddAsync(IReadOnlyCollection<KaleidoOutboxEvent> entries, CancellationToken cancellationToken)
        {
            await inner.AddAsync(entries, cancellationToken);
            foreach (var entry in entries)
            {
                events.Enqueue(entry);
            }
        }

        public Task<IReadOnlyList<KaleidoOutboxEvent>> ClaimEventsAsync(int maxCount, TimeSpan lease, CancellationToken cancellationToken) =>
            inner.ClaimEventsAsync(maxCount, lease, cancellationToken);

        public Task CompleteEventAsync(Guid eventId, CancellationToken cancellationToken) => inner.CompleteEventAsync(eventId, cancellationToken);

        public Task FailEventAsync(Guid eventId, DateTimeOffset? retryAtUtc, string errorMessage, CancellationToken cancellationToken) =>
            inner.FailEventAsync(eventId, retryAtUtc, errorMessage, cancellationToken);

        public Task RecordRelayAsync(KaleidoOutboxRelay relay, CancellationToken cancellationToken) => inner.RecordRelayAsync(relay, cancellationToken);

        public Task<KaleidoOutboxStatus> GetStatusAsync(DateTimeOffset now, int backlogMaxCount, CancellationToken cancellationToken) =>
            inner.GetStatusAsync(now, backlogMaxCount, cancellationToken);
    }

    private sealed class CaptureLoggerProvider(ConcurrentQueue<string> messages) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(messages);
        public void Dispose() { }
    }

    private sealed class CaptureLogger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Enqueue($"{formatter(state, exception)} | {state} | {exception}");
    }

    private sealed class SignedExchangeHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = KaleidoCallContext.Of(request);
            if (call.Purpose == KaleidoCallPurpose.OnBehalfOfCaller && call.Caller is { } caller)
            {
                request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User(caller.Identity?.Name ?? "anonymous",
                    app: "relay-exchange", tokenId: Guid.NewGuid().ToString("N")));
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class CaptureProcessHandler : DelegatingHandler
    {
        public ConcurrentQueue<(KaleidoCallPurpose Purpose, string? CallerName, string? Authorization, string? CallerChain)> Sent { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = KaleidoCallContext.Of(request);
            Sent.Enqueue((call.Purpose, call.Caller?.Identity?.Name, request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues(KaleidoCorrelationHeaders.CallerChain, out var chain) ? Assert.Single(chain) : null));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class RegistrationHandler(TaskCompletionSource registered) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/registry/instances" && response.IsSuccessStatusCode)
            {
                registered.TrySetResult();
            }

            return response;
        }
    }

    [ProcessStep(DisplayName = "Downstream step", Description = "Publishes a process-state HTTP binding")]
    public sealed record DownstreamStep : IProcessStep;

    public sealed class DownstreamHandler : IProcessStepHandler<DownstreamStep>
    {
        public Task<ProcessStepHandlerResult> ExecuteAsync(DownstreamStep step, ProcessStepContext context, CancellationToken cancellationToken) =>
            Task.FromResult(ProcessStepHandlerResult.Success());
    }

    [ProcessStep(DisplayName = "Relay to downstream", Description = "Calls another service from a step handler")]
    public sealed record RelayStep : IProcessStep;

    public sealed class RelayHandler(IKaleidoProcessorClientFactory clients) : IProcessStepHandler<RelayStep>
    {
        public async Task<ProcessStepHandlerResult> ExecuteAsync(RelayStep step, ProcessStepContext context, CancellationToken cancellationToken)
        {
            await clients.GetClient("downstream").GetProcessStateAsync(Guid.NewGuid(), cancellationToken);
            return ProcessStepHandlerResult.Success();
        }
    }

    public sealed record DelegatedRecord : IQueryContext
    {
        [Description("The record code")]
        [Filterable(FilterOperator.Equals)]
        public string Code { get; init; } = string.Empty;
    }

    [QuerySource(DisplayName = "Downstream records", Description = "Reads another service in the caller's scope")]
    public sealed class DelegatedRecordSource(IKaleidoProcessorClientFactory clients) : IDelegatedQuerySource<DelegatedRecord, DelegatedRecord>
    {
        public async Task<QueryResult<DelegatedRecord>> ExecuteAsync(IQueryRequest<EmptyQueryViewParameters> request, CancellationToken cancellationToken)
        {
            await clients.GetClient("downstream").GetProcessStateAsync(Guid.NewGuid(), cancellationToken);
            return new QueryResult<DelegatedRecord>(0, 0, 0, []);
        }
    }
}

using System.Collections.Concurrent;
using System.Net;
using Kaleido.Clients.Http;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Hosting.Http.FunctionalTests;

public sealed class LocalOutboundHttpFunctionalTests
{
    private static readonly (string Name, string Version)[] DirectTargets = [("catalog", "2"), ("inventory", "3")];
    private static readonly string[] ClientNames = ["kaleido-registry", "kaleido-queryable", "kaleido-process"];
    private static readonly string[] ExpectedDirectPaths =
    [
        "https://catalog.test/registry", "https://catalog.test/queryable/catalogsource/query",
        "https://catalog.test/processes/steps/revieworderstep",
        "https://inventory.test/registry", "https://inventory.test/queryable/catalogsource/query",
        "https://inventory.test/processes/steps/revieworderstep",
    ];
    private static readonly string[] ExpectedSwappedReads =
    [
        "https://inventory.test/registry", "https://catalog.test/registry",
    ];
    private static readonly string[] ExpectedRecoveredCalls =
    [
        "https://catalog.test/registry", "https://catalog.test/registry",
        "https://catalog.test/registry", "https://catalog.test/queryable/catalogsource/query",
    ];

    [Fact]
    public async Task KnownVersion_CallsOnlyTheTargetsLocalCatalogWithoutACentralAuthority()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "catalog",
            ServiceVersion = "2",
            Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                || type == typeof(Scenarios.ReviewOrderStep)
                || type == typeof(Scenarios.ReviewOrderHandler),
        })
            .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
            .AddInMemoryProviders();
        await using var target = builder.Build();
        target.MapKaleido();
        await target.StartAsync(TestContext.Current.CancellationToken);

        using var consumer = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            })
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kaleido:Targets:0:ServiceName"] = "catalog",
                ["Kaleido:Targets:0:ServiceVersion"] = "2",
                ["Kaleido:Targets:0:BaseUrl"] = "https://catalog.test/",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddHttpClients();
                services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = target.GetTestServer().CreateHandler()));
                services.Configure<HttpClientFactoryOptions>("kaleido-queryable", options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = target.GetTestServer().CreateHandler()));
                services.Configure<HttpClientFactoryOptions>("kaleido-process", options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = target.GetTestServer().CreateHandler()));
            })
            .Build();
        await consumer.StartAsync(TestContext.Current.CancellationToken);
        using var scope = consumer.Services.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>();
        var client = factory.GetClient("catalog", "2");

        var result = await client.QuerySourceAsync<Scenarios.CatalogRecord>(nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken);

        Assert.Equal("one", Assert.Single(result.Results).Name);
        var processor = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>();
        var step = await processor.GetClient("catalog", "2").ExecuteStepAsync(
            new Scenarios.ReviewOrderStep { Code = "A-1" }, processId: null, idempotencyKey: null,
            TestContext.Current.CancellationToken);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(step.Steps).ExecutionStatus);
        var soleVersion = await factory.GetClient("catalog").QuerySourceAsync<Scenarios.CatalogRecord>(
            nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken);
        Assert.Equal("one", Assert.Single(soleVersion.Results).Name);
        using var local = await target.GetTestClient().GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        using var central = await target.GetTestClient().GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, central.StatusCode);
        await consumer.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TwoDirectTargets_UseTheirOwnLocalCatalogAndUnprefixedOperations_AndRejectSwappedIdentities()
    {
        await using var catalog = await StartTargetAsync("catalog", "2");
        await using var inventory = await StartTargetAsync("inventory", "3");
        var calls = new ConcurrentQueue<(Uri Uri, HttpMethod Method, string? Authorization, string? IdempotencyKey)>();
        var targets = DirectTargets;

        using (var consumer = CreateConsumer(swapped: false))
        {
            await consumer.StartAsync(TestContext.Current.CancellationToken);
            using var scope = consumer.Services.CreateScope();
            var queries = scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>();
            var processes = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>();
            foreach (var (name, version) in targets)
            {
                var query = await queries.GetClient(name, version).QuerySourceAsync<Scenarios.CatalogRecord>(
                    nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken);
                Assert.Equal("one", Assert.Single(query.Results).Name);
                var step = await processes.GetClient(name, version).ExecuteStepAsync(
                    new Scenarios.ReviewOrderStep { Code = "A-1" }, processId: null, idempotencyKey: name + "-00000000000000000000000000000000",
                    TestContext.Current.CancellationToken);
                Assert.Equal(version, step.ServiceVersion);
                Assert.Equal(StepExecutionStatus.Completed, Assert.Single(step.Steps).ExecutionStatus);
            }

            await consumer.StopAsync(TestContext.Current.CancellationToken);
        }

        var successfulCalls = calls.ToArray();
        Assert.Equal(6, successfulCalls.Length);
        Assert.Equal(ExpectedDirectPaths.OrderBy(path => path), successfulCalls.Select(call => call.Uri.AbsoluteUri).OrderBy(path => path));
        Assert.Equal(2, successfulCalls.Count(call => call.Method == HttpMethod.Get));
        Assert.Equal(4, successfulCalls.Count(call => call.Method == HttpMethod.Post));
        Assert.All(successfulCalls, call => Assert.Null(call.Authorization));
        Assert.All(successfulCalls.Where(call => call.Method == HttpMethod.Get), call => Assert.Null(call.IdempotencyKey));
        Assert.Equal(new string?[] { null, "catalog-00000000000000000000000000000000", null, "inventory-00000000000000000000000000000000" },
            successfulCalls.Where(call => call.Method == HttpMethod.Post).Select(call => call.IdempotencyKey));

        using (var swapped = CreateConsumer(swapped: true))
        {
            await swapped.StartAsync(TestContext.Current.CancellationToken);
            using var scope = swapped.Services.CreateScope();
            var queries = scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>();
            var processes = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>();
            foreach (var (name, version) in targets)
            {
                await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => queries.GetClient(name, version)
                    .QuerySourceAsync<Scenarios.CatalogRecord>(nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken));
                await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => processes.GetClient(name, version)
                    .ExecuteStepAsync(new Scenarios.ReviewOrderStep { Code = "A-1" }, processId: null,
                        idempotencyKey: name + "-rejected", TestContext.Current.CancellationToken));
            }

            await swapped.StopAsync(TestContext.Current.CancellationToken);
        }

        var rejectedCalls = calls.ToArray().Skip(successfulCalls.Length).ToArray();
        foreach (var path in ExpectedSwappedReads)
        {
            Assert.Contains(rejectedCalls, call => call.Uri.AbsoluteUri == path);
        }

        Assert.All(rejectedCalls, call =>
        {
            Assert.Contains(call.Uri.AbsoluteUri, ExpectedSwappedReads);
            Assert.Equal(HttpMethod.Get, call.Method);
            Assert.Null(call.Authorization);
            Assert.Null(call.IdempotencyKey);
        });

        async Task<WebApplication> StartTargetAsync(string name, string version)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddKaleido(builder.Configuration, new()
            {
                ServiceName = name,
                ServiceVersion = version,
                Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                    || type == typeof(Scenarios.ReviewOrderStep)
                    || type == typeof(Scenarios.ReviewOrderHandler),
            })
                .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
                .AddInMemoryProviders();
            var app = builder.Build();
            app.MapKaleido();
            await app.StartAsync(TestContext.Current.CancellationToken);
            return app;
        }

        IHost CreateConsumer(bool swapped) => Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            })
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kaleido:Targets:0:ServiceName"] = "catalog",
                ["Kaleido:Targets:0:ServiceVersion"] = "2",
                ["Kaleido:Targets:0:BaseUrl"] = swapped ? "https://inventory.test/" : "https://catalog.test/",
                ["Kaleido:Targets:1:ServiceName"] = "inventory",
                ["Kaleido:Targets:1:ServiceVersion"] = "3",
                ["Kaleido:Targets:1:BaseUrl"] = swapped ? "https://catalog.test/" : "https://inventory.test/",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddHttpClients();
                foreach (var name in ClientNames)
                {
                    services.Configure<HttpClientFactoryOptions>(name, options =>
                        options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler =
                            new OriginDispatchHandler(catalog.GetTestServer().CreateHandler(), inventory.GetTestServer().CreateHandler(), calls)));
                }
            })
            .Build();
    }

    [Fact]
    public async Task DownDirectTarget_DoesNotBlockStartup_AndBackgroundRetryHydratesCatalogAcrossScopes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "catalog",
            ServiceVersion = "2",
            Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                || type == typeof(Scenarios.ReviewOrderStep)
                || type == typeof(Scenarios.ReviewOrderHandler),
        })
            .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
            .AddInMemoryProviders();
        await using var target = builder.Build();
        target.MapKaleido();

        var clock = new RetryObservingClock(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var destination = new LateTargetState();
        using var consumer = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            })
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kaleido:Targets:0:ServiceName"] = "catalog",
                ["Kaleido:Targets:0:ServiceVersion"] = "2",
                ["Kaleido:Targets:0:BaseUrl"] = "https://catalog.test/",
                ["Kaleido:Resilience:Enabled"] = "false",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddHttpClients();
                foreach (var name in ClientNames)
                {
                    services.Configure<HttpClientFactoryOptions>(name, options =>
                        options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new LateTargetHandler(target, destination)));
                }
            })
            .Build();

        // The target is built but not started: a real outbound Registry read fails at the transport boundary.
        await consumer.StartAsync(TestContext.Current.CancellationToken);
        await destination.Unavailable.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await clock.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using (var firstScope = consumer.Services.CreateScope())
        {
            var queries = firstScope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>();
            await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => queries.GetClient("catalog", "2")
                .QuerySourceAsync<Scenarios.CatalogRecord>(nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken));
        }

        await target.StartAsync(TestContext.Current.CancellationToken);
        destination.Online = true;
        clock.Advance(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(1));
        Assert.Equal(0, destination.SuccessfulRegistryReads);
        clock.Advance(TimeSpan.FromTicks(1));
        await destination.HydratedRead.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        using (var laterScope = consumer.Services.CreateScope())
        {
            var queries = laterScope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>();
            var result = await queries.GetClient("catalog", "2").QuerySourceAsync<Scenarios.CatalogRecord>(
                nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken);
            Assert.Equal("one", Assert.Single(result.Results).Name);
        }

        Assert.Equal(1, destination.SuccessfulRegistryReads);
        Assert.Equal(ExpectedRecoveredCalls, destination.Calls.Select(uri => uri.AbsoluteUri));
        using var central = await target.GetTestClient().GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, central.StatusCode);
        await consumer.StopAsync(TestContext.Current.CancellationToken);
    }

    private sealed class RetryObservingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => waiting.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(1))
            {
                waiting.TrySetResult();
            }

            return timer;
        }
    }

    private sealed class LateTargetState
    {
        private int successfulRegistryReads;
        private int online;

        public bool Online
        {
            get => Volatile.Read(ref online) != 0;
            set => Volatile.Write(ref online, value ? 1 : 0);
        }

        public ConcurrentQueue<Uri> Calls { get; } = new();

        public TaskCompletionSource Unavailable { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource HydratedRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int SuccessfulRegistryReads => Volatile.Read(ref successfulRegistryReads);

        public void RegistryReadSucceeded()
        {
            Interlocked.Increment(ref successfulRegistryReads);
            HydratedRead.TrySetResult();
        }
    }

    private sealed class LateTargetHandler(WebApplication target, LateTargetState state) : HttpMessageHandler
    {
        private HttpMessageInvoker? destination;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("A direct target URI is required.");
            state.Calls.Enqueue(uri);
            if (!state.Online)
            {
                state.Unavailable.TrySetResult();
                throw new HttpRequestException("The direct target is not running yet.");
            }

            destination ??= new HttpMessageInvoker(target.GetTestServer().CreateHandler());
            var response = await destination.SendAsync(request, cancellationToken);
            if (uri.AbsolutePath == "/registry" && response.IsSuccessStatusCode)
            {
                state.RegistryReadSucceeded();
            }

            return response;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                destination?.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class OriginDispatchHandler(HttpMessageHandler catalog, HttpMessageHandler inventory,
        ConcurrentQueue<(Uri Uri, HttpMethod Method, string? Authorization, string? IdempotencyKey)> calls) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _catalog = new(catalog);
        private readonly HttpMessageInvoker _inventory = new(inventory);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("An absolute target URI is required.");
            if (!uri.IsAbsoluteUri)
            {
                throw new InvalidOperationException("An absolute target URI is required.");
            }

            var destination = uri.GetLeftPart(UriPartial.Authority) switch
            {
                "https://catalog.test" => _catalog,
                "https://inventory.test" => _inventory,
                _ => throw new InvalidOperationException($"Unexpected direct target origin: {uri}"),
            };
            calls.Enqueue((uri, request.Method, request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues(KaleidoIdempotencyHeaders.IdempotencyKey, out var keys) ? Assert.Single(keys) : null));
            return destination.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _catalog.Dispose();
                _inventory.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

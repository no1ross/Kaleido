using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Kaleido.Clients;
using Kaleido.Transport.Client.Calls;
using Kaleido.Transport.Client.Registration;
using Kaleido.Observability;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Kaleido.Hosting.AspNet.FunctionalTests;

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

    [Fact]
    public async Task KnownVersion_CallsOnlyTheTargetsLocalCatalogWithoutACentralAuthority()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "catalog",
            ServiceVersion = "2",
            Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                || type == typeof(Scenarios.ReviewOrderStep)
                || type == typeof(Scenarios.ReviewOrderHandler),
        })
            .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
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
                ["Kaleido:Client:Targets:0:ServiceName"] = "catalog",
                ["Kaleido:Client:Targets:0:ServiceVersion"] = "2",
                ["Kaleido:Client:Targets:0:BaseUrl"] = "https://catalog.test/",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddClients();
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
    public async Task DirectHttpTarget_UsesAppCredentialsForStartupAndCallerCredentialsForPinnedOperations()
    {
        var publisher = WebApplication.CreateBuilder();
        publisher.WebHost.UseTestServer().UseUrls("https://localhost");
        publisher.Services.AddTestJwtBearer();
        publisher.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        publisher.Services.AddKaleido(publisher.Configuration, new()
        {
            ServiceName = "catalog",
            ServiceVersion = "2",
            Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                || type == typeof(Scenarios.ReviewOrderStep)
                || type == typeof(Scenarios.ReviewOrderHandler),
        })
            .AddHosting(new() { LocalReaderPolicy = "registry-reader" })
            .AddInMemoryProviders();
        await using var target = publisher.Build();
        target.UseAuthentication();
        target.UseAuthorization();
        target.MapKaleido();
        await target.StartAsync(TestContext.Current.CancellationToken);

        var calls = new ConcurrentQueue<(Uri Uri, HttpMethod Method, string? Authorization, string? IdempotencyKey)>();
        var consumer = WebApplication.CreateBuilder();
        consumer.WebHost.UseTestServer().UseUrls("https://localhost");
        consumer.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Client:Targets:0:ServiceName"] = "catalog",
            ["Kaleido:Client:Targets:0:ServiceVersion"] = "2",
            ["Kaleido:Client:Targets:0:BaseUrl"] = "https://catalog.test/",
        });
        consumer.Services.AddTestJwtBearer();
        consumer.Services.AddAuthorization();
        consumer.Services.AddHttpContextAccessor();
        consumer.Services.AddScoped<IKaleidoInboundCallerAccessor, HostInboundCaller>();
        consumer.Services.AddKaleido(consumer.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddKaleidoClientHandler<DirectHttpCredentials>().AddClients();
        foreach (var name in ClientNames)
        {
            consumer.Services.Configure<HttpClientFactoryOptions>(name, options =>
                options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler =
                    new OriginDispatchHandler(target.GetTestServer().CreateHandler(), target.GetTestServer().CreateHandler(), calls)));
        }

        await using var app = consumer.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPost("/invoke", async (IKaleidoProcessorClientFactory processes, IKaleidoQueryableClientFactory queries,
            CancellationToken cancellationToken) =>
        {
            var step = await processes.GetClient("catalog", "2").ExecuteStepAsync(
                new Scenarios.ReviewOrderStep { Code = "A-1" }, null, Guid.NewGuid().ToString("N"), cancellationToken);
            var state = await processes.GetClient("catalog", "2").GetProcessStateAsync(step.ProcessId, cancellationToken);
            var query = await queries.GetClient("catalog", "2").QuerySourceAsync<Scenarios.CatalogRecord>(
                nameof(Scenarios.CatalogSource), new QueryRequest(), cancellationToken);
            return Results.Text($"{step.ServiceVersion}/{state?.ServiceVersion}/{query.Results.Single().Name}");
        }).RequireAuthorization();
        app.MapPost("/unsupported", async (IKaleidoQueryableClientFactory queries, CancellationToken cancellationToken) =>
        {
            await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => queries.GetClient("catalog", "2")
                .QuerySourceAsync<Scenarios.CatalogRecord>("UnpublishedSource", new QueryRequest(), cancellationToken));
            return Results.NoContent();
        }).RequireAuthorization();
        await app.StartAsync(TestContext.Current.CancellationToken);

        var startup = Assert.Single(calls);
        Assert.Equal("https://catalog.test/registry", startup.Uri.AbsoluteUri);
        Assert.Equal(HttpMethod.Get, startup.Method);
        Assert.Equal(AppAuthorization, startup.Authorization);
        using var http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(UserAuthorization);
        using var response = await http.PostAsync("/invoke", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2/2/one", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var before = calls.Count;
        using var unsupported = await http.PostAsync("/unsupported", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, unsupported.StatusCode);
        Assert.Equal(before, calls.Count);
        Assert.Equal(1, calls.Count(call => call.Uri.AbsolutePath == "/registry"));
        Assert.All(calls.Where(call => call.Uri.AbsolutePath != "/registry"), call => Assert.Equal(UserAuthorization, call.Authorization));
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
            var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => swapped.StartAsync(TestContext.Current.CancellationToken));
            Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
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
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
            builder.WebHost.UseTestServer().UseUrls("https://localhost");
            builder.Services.AddKaleido(builder.Configuration, new()
            {
                ServiceName = name,
                ServiceVersion = version,
                Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                    || type == typeof(Scenarios.ReviewOrderStep)
                    || type == typeof(Scenarios.ReviewOrderHandler),
            })
                .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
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
                ["Kaleido:Client:Targets:0:ServiceName"] = "catalog",
                ["Kaleido:Client:Targets:0:ServiceVersion"] = "2",
                ["Kaleido:Client:Targets:0:BaseUrl"] = swapped ? "https://inventory.test/" : "https://catalog.test/",
                ["Kaleido:Client:Targets:1:ServiceName"] = "inventory",
                ["Kaleido:Client:Targets:1:ServiceVersion"] = "3",
                ["Kaleido:Client:Targets:1:BaseUrl"] = swapped ? "https://catalog.test/" : "https://inventory.test/",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddClients();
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
    public async Task DownDirectTarget_FailsStartupWithoutAProtocolRetry()
    {
        var attempts = 0;
        using var consumer = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            })
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kaleido:Client:Targets:0:ServiceName"] = "catalog",
                ["Kaleido:Client:Targets:0:ServiceVersion"] = "2",
                ["Kaleido:Client:Targets:0:BaseUrl"] = "https://catalog.test/",
                ["Kaleido:Client:Resilience:Enabled"] = "false",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddClients();
                foreach (var name in ClientNames)
                {
                    services.Configure<HttpClientFactoryOptions>(name, options =>
                        options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler =
                            new UnavailableTargetHandler(() => Interlocked.Increment(ref attempts))));
                }
            })
            .Build();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => consumer.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Equal(1, attempts);
    }

    private static readonly string AppAuthorization = TestJwtAuthentication.Bearer(
        TestTokenIssuer.App("consumer", ["registry-reader"])).ToString();
    private static readonly string UserAuthorization = TestJwtAuthentication.Bearer(
        TestTokenIssuer.User("alice", ["reviewer", "reader"])).ToString();

    private sealed class HostInboundCaller(IHttpContextAccessor inbound) : IKaleidoInboundCallerAccessor
    {
        public bool IsInboundRequest => inbound.HttpContext is not null;
        public ClaimsPrincipal? Principal => inbound.HttpContext?.User;
        public string? Credential => inbound.HttpContext?.Request.Headers.Authorization.ToString();
        public void Set(ClaimsPrincipal? principal, string? credential) => throw new NotSupportedException();
    }

    private sealed class DirectHttpCredentials : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = KaleidoCallContext.Of(request);
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(call.Purpose == KaleidoCallPurpose.ServiceOwn
                ? AppAuthorization
                : call.CallerAuthorization ?? throw new InvalidOperationException("The caller's authorization is required."));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class UnavailableTargetHandler(Action attempted) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            attempted();
            return Task.FromException<HttpResponseMessage>(new HttpRequestException("The direct target is unavailable."));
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

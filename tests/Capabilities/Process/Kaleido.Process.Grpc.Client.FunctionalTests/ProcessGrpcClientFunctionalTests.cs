using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Queryable.Grpc.V1;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;
using Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Process.Grpc.Client.FunctionalTests;

public sealed class ProcessGrpcClientFunctionalTests
{
    [Fact]
    public async Task PinnedClient_ExecutesReadsStateAndDoesNotRunAKeyedStepTwice()
    {
        await using var publisher = BuildPublisher();
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        var reader = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("consumer", ["reviewer"])).ToString();
        var channelsCreated = 0;
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(token));
        builder.Services.AddSingleton<IKaleidoCorrelationContextAccessor>(new FixedCorrelationContext(new KaleidoCorrelationContext
        {
            RequestId = "origin-request",
            Origin = "mcp",
            ExecutingStepName = "CallerStep",
        }));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(ProcessGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddGrpcClients(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(reader, publisher.GetTestServer().CreateHandler()),
            }), origin =>
            {
                Interlocked.Increment(ref channelsCreated);
                return GrpcChannel.ForAddress(origin, new GrpcChannelOptions
                {
                    HttpHandler = publisher.GetTestServer().CreateHandler(),
                });
            });
        await using var consumer = builder.Build();
        using var scope = consumer.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>().GetClient("clinic", "1");
        var key = Guid.NewGuid().ToString("N");

        var first = await client.ExecuteStepAsync(new ReviewOrderStep("one"), processId: null, idempotencyKey: key,
            TestContext.Current.CancellationToken);
        var replay = await client.ExecuteStepAsync(new ReviewOrderStep("one"), processId: null, idempotencyKey: key,
            TestContext.Current.CancellationToken);
        var state = await client.GetProcessStateAsync(first.ProcessId, TestContext.Current.CancellationToken);
        var missing = await client.GetProcessStateAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Null(missing);
        Assert.Equal("1", first.ServiceVersion);
        Assert.Equal(first.ProcessId, replay.ProcessId);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(first.Steps).ExecutionStatus);
        Assert.Equal("1", Assert.IsType<ProcessStateSnapshot>(state).ServiceVersion);
        var observed = Assert.IsType<KaleidoCorrelationContext>(publisher.Services.GetRequiredService<ReviewCounter>().Observed);
        Assert.Equal(1, publisher.Services.GetRequiredService<ReviewCounter>().Calls);
        Assert.Equal("origin-request", observed.RequestId);
        Assert.Equal("mcp", observed.Origin);
        Assert.Equal("consumer", observed.CallingProcessorName);
        Assert.Equal("CallerStep", observed.CallingStepName);
        Assert.Equal("consumer", observed.CallerActor);
        var rejected = await Assert.ThrowsAsync<RpcException>(() => client.ExecuteStepAsync(
            new ReviewOrderStep("different"), processId: null, idempotencyKey: key,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.FailedPrecondition, rejected.StatusCode);
        Assert.Equal(0, publisher.Services.GetRequiredService<HttpTrap>().Calls);
        Assert.Equal(1, publisher.Services.GetRequiredService<ReviewCounter>().Calls);
        Assert.Equal(1, channelsCreated);

        // An omitted key must be generated for the wire call rather than rejected as blank.
        var generated = await client.ExecuteStepAsync(new ReviewOrderStep("new"), processId: null,
            idempotencyKey: null, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEqual(first.ProcessId, generated.ProcessId);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(generated.Steps).ExecutionStatus);
        Assert.Equal(2, publisher.Services.GetRequiredService<ReviewCounter>().Calls);
    }

    [Fact]
    public async Task KeyedGrpcWrite_LostReplyRetriesTheSameCallWithoutUsingTheAvailableHttpRoute()
    {
        await using var publisher = BuildPublisher();
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        var reader = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        var credential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("consumer", ["reviewer"])).ToString();
        var time = new RetryClock(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
        var handler = new LostResponseOnceHandler(publisher.GetTestServer().CreateHandler());
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(credential));
        builder.Services.AddSingleton<IKaleidoCorrelationContextAccessor>(new FixedCorrelationContext(
            new KaleidoCorrelationContext { RequestId = "retry-request" }));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(ProcessGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddGrpcClients(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(reader, publisher.GetTestServer().CreateHandler()),
            }), origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions { HttpHandler = handler }));
        await using var consumer = builder.Build();
        using var scope = consumer.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>().GetClient("clinic", "1");
        var pending = client.ExecuteStepAsync(new ReviewOrderStep("one"), processId: null,
            idempotencyKey: Guid.NewGuid().ToString("N"), cancellationToken: TestContext.Current.CancellationToken);
        await handler.FirstResponseLost.WaitAsync(TestContext.Current.CancellationToken);
        await time.RetryScheduled.WaitAsync(TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(2));
        var result = await pending;
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(result.Steps).ExecutionStatus);
        Assert.Equal(2, handler.Attempts);
        Assert.Equal(["retry-request", "retry-request"], handler.RequestIds);
        Assert.Equal(1, publisher.Services.GetRequiredService<ReviewCounter>().Calls);
        Assert.Equal(0, publisher.Services.GetRequiredService<HttpTrap>().Calls);
    }

    [Fact]
    public async Task CallerScopedGrpcHop_DoesNotUpgradeAUserToTheHostServiceCredential()
    {
        await using var publisher = BuildPublisher();
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        await using var proxy = BuildQueryableProxy(publisher);
        await proxy.StartAsync(TestContext.Current.CancellationToken);
        using var deniedChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob", ["reader"])),
                proxy.GetTestServer().CreateHandler()),
        });
        var request = new QueryRequestV1 { Source = nameof(ForwardingSource) };
        var headers = new Metadata { { KaleidoGrpcMetadataNames.RequestId, "origin-action" } };
        var denied = await Assert.ThrowsAsync<RpcException>(async () => await new ProtoQueryable.KaleidoQueryableClient(deniedChannel)
            .QueryAsync(request, headers, cancellationToken: TestContext.Current.CancellationToken));
        Assert.NotEqual(StatusCode.OK, denied.StatusCode);
        Assert.Equal(0, publisher.Services.GetRequiredService<ReviewCounter>().Calls);

        using var allowedChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer"])),
                proxy.GetTestServer().CreateHandler()),
        });
        var allowed = await new ProtoQueryable.KaleidoQueryableClient(allowedChannel).QueryAsync(request, headers,
            cancellationToken: TestContext.Current.CancellationToken);
        var result = JsonSerializer.Deserialize<ForwardingRecord>(Assert.Single(allowed.Rows).ValueJson.Span, JsonSerializerOptions.Web);
        var observed = Assert.IsType<KaleidoCorrelationContext>(publisher.Services.GetRequiredService<ReviewCounter>().Observed);
        Assert.True(Guid.TryParse(Assert.IsType<ForwardingRecord>(result).ProcessId, out _));
        Assert.Equal(1, publisher.Services.GetRequiredService<ReviewCounter>().Calls);
        Assert.Equal("user-alice", observed.CallerId);
        Assert.Equal("origin-action", observed.RequestId);
        Assert.NotEqual("consumer", observed.CallerActor);
    }

    [Fact]
    public async Task CentralGateway_PinsBothCapabilityCallsToTheRegisteredGrpcVersion()
    {
        await using var publisher = BuildPublisher(withQuery: true);
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        await using var authority = BuildAuthority();
        await authority.StartAsync(TestContext.Current.CancellationToken);
        await RegisterPublisherAsync(publisher, authority);
        var gateway = new GatewayCapture();
        await using var consumer = BuildCentralConsumer(authority, publisher, gateway);
        await consumer.StartAsync(TestContext.Current.CancellationToken);
        await consumer.Services.GetRequiredService<ICentralRegistrySource>().SyncAsync(force: true,
            TestContext.Current.CancellationToken);
        using var scope = consumer.Services.CreateScope();
        var process = await scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>()
            .GetClient("clinic", "1").ExecuteStepAsync(new ReviewOrderStep("one"), processId: null,
                idempotencyKey: Guid.NewGuid().ToString("N"), cancellationToken: TestContext.Current.CancellationToken);
        var query = await scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>()
            .GetClient("clinic", "1").QuerySourceAsync<CatalogRecord>(nameof(CatalogSource),
                new QueryRequest(), TestContext.Current.CancellationToken);

        var rejected = await Assert.ThrowsAsync<RpcException>(() => scope.ServiceProvider
            .GetRequiredService<IKaleidoQueryableClientFactory>().GetClient("clinic", "1")
            .QuerySourceAsync<CatalogRecord>(nameof(CatalogSource), new QueryRequest(new QueryBody(
                Filter: new QueryFilterNode(new QueryFilterCondition("unknown", FilterOperator.Equals, ["one"]), Group: null))),
                TestContext.Current.CancellationToken));

        Assert.Equal("1", process.ServiceVersion);
        Assert.Equal("one", Assert.Single(query.Results).Name);
        Assert.Equal(StatusCode.InvalidArgument, rejected.StatusCode);
        Assert.Equal(0, publisher.Services.GetRequiredService<HttpTrap>().Calls);
        Assert.Equal(3, gateway.Routes.Count);
        Assert.All(gateway.Routes, route => Assert.Equal(("clinic", "1"), route));
    }

    private static WebApplication BuildQueryableProxy(WebApplication publisher)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        var reader = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        var serviceCredential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("consumer", ["reviewer"])).ToString();
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(serviceCredential));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(ForwardingSource).Assembly],
            TypeFilter = type => type == typeof(ForwardingSource),
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddEventing()
            .AddQueryable()
            .AddQueryableGrpcServer()
            .AddGrpcClients(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(reader, publisher.GetTestServer().CreateHandler()),
            }), origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = publisher.GetTestServer().CreateHandler(),
            }))
            .AddInMemoryProviders();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapQueryableGrpc();
        return app;
    }

    private static WebApplication BuildAuthority()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("registrant", policy => policy.RequireAuthenticatedUser().RequireRole("registrant").RequireClaim("client_id"));
            options.AddPolicy("reader", policy => policy.RequireAuthenticatedUser().RequireRole("reader").RequireClaim("client_id"));
        });
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "control",
            ServiceVersion = "1",
            Assemblies = [typeof(ProcessGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddControlRegistry(new KaleidoRegistryOptions { RegistrantPolicy = "registrant", ReaderPolicy = "reader" })
            .AddInMemoryRegistryStore()
            .AddCentralRegistryGrpcServer();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoControlRegistryGrpc();
        return app;
    }

    private static async Task RegisterPublisherAsync(WebApplication publisher, WebApplication authority)
    {
        var readerToken = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        using var readerChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(readerToken, publisher.GetTestServer().CreateHandler()),
        });
        using var reader = new KaleidoLocalRegistryGrpcClient(readerChannel,
            new ServiceReference { Name = "clinic", Version = "1" });
        var local = await reader.ReadAsync(TestContext.Current.CancellationToken);
        var published = Assert.Single(local.Services);
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = "http://localhost/" });
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("clinic", ["registrant", "Kaleido.Registrant.clinic"])).ToString();
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(token));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(ProcessGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
        {
            HttpHandler = authority.GetTestServer().CreateHandler(),
        }));
        await using var registrar = builder.Build();
        using var scope = registrar.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>().RegisterAsync(new RegistryRegistration
        {
            Contract = local.Contract,
            Service = published.Id,
            BuildVersion = "1.0.0-preview.1",
            InstanceId = Guid.NewGuid(),
            Processes = published.Processes,
            Queryables = published.Queryables,
            Routing = local.Routing,
        }, TestContext.Current.CancellationToken);
    }

    private static WebApplication BuildCentralConsumer(WebApplication authority, WebApplication publisher, GatewayCapture gateway)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = "http://localhost/" });
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("consumer", ["reader", "reviewer"])).ToString();
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(token));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(ProcessGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddRegistryGrpcParticipation(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = authority.GetTestServer().CreateHandler(),
            }))
            .AddGrpcClients(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new GatewayRoutingHandler(gateway, publisher.GetTestServer().CreateHandler()),
            }));
        return builder.Build();
    }

    private sealed class HttpTrap
    {
        public int Calls { get; private set; }

        public void Hit() => Calls++;
    }

    private sealed class RetryClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource _scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task RetryScheduled => _scheduled.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (period == Timeout.InfiniteTimeSpan && dueTime > TimeSpan.Zero && dueTime < TimeSpan.FromSeconds(3))
            {
                _scheduled.TrySetResult();
            }

            return timer;
        }
    }

    private sealed class LostResponseOnceHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly TaskCompletionSource _lost = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstResponseLost => _lost.Task;

        public int Attempts { get; private set; }

        public List<string> RequestIds { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Attempts++;
            RequestIds.Add(Assert.Single(request.Headers.GetValues(KaleidoGrpcMetadataNames.RequestId)));
            var response = await base.SendAsync(request, cancellationToken);
            if (Attempts == 1)
            {
                await response.Content.ReadAsByteArrayAsync(cancellationToken);
                response.Dispose();
                _lost.TrySetResult();
                throw new HttpRequestException("The first gRPC reply was lost after Process committed its state.");
            }

            return response;
        }
    }

    private sealed class GatewayCapture
    {
        public List<(string Service, string Version)> Routes { get; } = [];
    }

    private sealed class GatewayRoutingHandler(GatewayCapture gateway, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("localhost", request.RequestUri?.Host);
            var service = Assert.Single(request.Headers.GetValues(KaleidoGrpcMetadataNames.TargetService));
            var version = Assert.Single(request.Headers.GetValues(KaleidoGrpcMetadataNames.TargetVersion));
            gateway.Routes.Add((service, version));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private static WebApplication BuildPublisher(bool withQuery = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        builder.Services.AddSingleton<ReviewCounter>();
        builder.Services.AddSingleton<HttpTrap>();
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(Scenarios.ReviewOrderStep).Assembly],
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios", StringComparison.Ordinal) == true
                && type != typeof(ForwardingSource),
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddEventing()
            .AddProcess()
            .AddProcessGrpcServer();
        if (withQuery)
        {
            kaleido.AddQueryable().AddQueryableGrpcServer();
        }

        kaleido.AddLocalRegistryGrpcServer("registry-reader").AddInMemoryProviders();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapProcessGrpc();
        if (withQuery)
        {
            app.MapQueryableGrpc();
        }

        app.MapKaleidoLocalRegistryGrpc();
        app.MapPost("/processes/execute", (HttpTrap trap) =>
        {
            trap.Hit();
            return "unexpected-http-process";
        });
        app.MapPost("/queryable/catalogsource/query", (HttpTrap trap) =>
        {
            trap.Hit();
            return "unexpected-http-query";
        });
        return app;
    }

    private sealed record ReviewOrderStep(string Code);

    private sealed record FixedCorrelationContext(KaleidoCorrelationContext Current) : IKaleidoCorrelationContextAccessor;

    private sealed class ServiceCredentials(string token) : IKaleidoGrpcCredentials
    {
        public ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(token);

        public ValueTask<string?> CallerAuthorizationAsync(ClaimsPrincipal caller, string? inboundAuthorization,
            CancellationToken cancellationToken) => ValueTask.FromResult<string?>(inboundAuthorization);
    }

    private sealed class AuthorizationHandler(AuthenticationHeaderValue authorization, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = authorization;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

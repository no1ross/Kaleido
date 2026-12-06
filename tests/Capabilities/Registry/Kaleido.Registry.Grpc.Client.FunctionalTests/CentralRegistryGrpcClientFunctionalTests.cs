using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Client.FunctionalTests;

public sealed class CentralRegistryGrpcClientFunctionalTests
{
    [Fact]
    public async Task ExplicitGrpcClient_RegistersReadsRenewsAndDeregistersWithoutAnHttpAdapter()
    {
        await using var authority = BuildAuthority();
        await authority.StartAsync(TestContext.Current.CancellationToken);
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("clinic",
            ["reader", "registrant", "Kaleido.Registrant.clinic"])).ToString();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = "http://localhost/" });
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new AppCredentials(token));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(CentralRegistryGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
        {
            HttpHandler = authority.GetTestServer().CreateHandler(),
        }));
        await using var clientHost = builder.Build();
        using var scope = clientHost.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>();
        var instanceId = Guid.Parse("b64fbd42-dccc-4057-9f87-2f8d262a0b90");
        var contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };

        var lease = await client.RegisterAsync(new RegistryRegistration
        {
            Contract = contract,
            Service = new ServiceReference { Name = "clinic", Version = "1" },
            BuildVersion = "1.0.0-preview.1",
            InstanceId = instanceId,
        }, TestContext.Current.CancellationToken);
        Assert.Equal(instanceId, lease.InstanceId);

        var first = await client.GetCapabilitiesAsync(etag: null, TestContext.Current.CancellationToken);
        Assert.Equal("clinic", Assert.Single(Assert.IsType<RegistryDocument>(first.Value).Services).Id.Name);
        var unchanged = await client.GetCapabilitiesAsync(first.ETag, TestContext.Current.CancellationToken);
        Assert.True(unchanged.NotModified);
        Assert.Null(unchanged.Value);
        Assert.Equal(first.ETag, unchanged.ETag);
        var availability = await client.GetAvailabilityAsync(etag: null, TestContext.Current.CancellationToken);
        Assert.Equal("clinic", Assert.Single(Assert.IsType<RegistryAvailabilityDocument>(availability.Value).Services).Service.Name);
        var visible = await client.GetRegistryAsync(etag: null, TestContext.Current.CancellationToken);
        Assert.Equal("clinic", Assert.Single(Assert.IsType<RegistryDocument>(visible.Value).Services).Id.Name);

        Assert.Equal(instanceId, (await client.HeartbeatAsync(instanceId, new RegistryHeartbeat { Contract = contract, Healthy = false },
            TestContext.Current.CancellationToken))?.InstanceId);
        await client.DeregisterAsync(instanceId, TestContext.Current.CancellationToken);
        Assert.Null(await client.HeartbeatAsync(instanceId, new RegistryHeartbeat { Contract = contract, Healthy = true },
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancelledGrpcRead_PropagatesCallerCancellationInsteadOfARpcFailure()
    {
        await using var authority = BuildAuthority();
        await authority.StartAsync(TestContext.Current.CancellationToken);
        using var handler = new BlockingHandler(authority.GetTestServer().CreateHandler());
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["reader"])).ToString();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = "http://localhost/" });
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new AppCredentials(token));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(CentralRegistryGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions { HttpHandler = handler }));
        await using var clientHost = builder.Build();
        using var scope = clientHost.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = client.GetCapabilitiesAsync(etag: null, cancellation.Token);
        await handler.Entered.WaitAsync(TestContext.Current.CancellationToken);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task ReaderOnlyParticipation_HydratesWithoutPublishingAnEmptyService()
    {
        await using var authority = BuildAuthority();
        await authority.StartAsync(TestContext.Current.CancellationToken);
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["reader"])).ToString();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = "http://localhost/" });
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new AppCredentials(token));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(CentralRegistryGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddRegistryGrpcParticipation(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = authority.GetTestServer().CreateHandler(),
            }));
        await using var readerHost = builder.Build();
        await readerHost.StartAsync(TestContext.Current.CancellationToken);
        using var scope = readerHost.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>();

        var catalog = await client.GetCapabilitiesAsync(etag: null, TestContext.Current.CancellationToken);

        Assert.Empty(Assert.IsType<RegistryDocument>(catalog.Value).Services);
        await readerHost.StopAsync(TestContext.Current.CancellationToken);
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
            Assemblies = [typeof(CentralRegistryGrpcClientFunctionalTests).Assembly],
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

    private sealed class BlockingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<HttpResponseMessage> _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => _blocked.TrySetCanceled(cancellationToken));
            _entered.TrySetResult();
            return await _blocked.Task;
        }
    }

    private sealed class AppCredentials(string token) : IKaleidoGrpcCredentials
    {
        public ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(token);

        public ValueTask<string?> CallerAuthorizationAsync(System.Security.Claims.ClaimsPrincipal caller,
            string? inboundAuthorization, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(inboundAuthorization);
    }
}

using System.Net.Http.Headers;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ProtoRegistry = Kaleido.Registry.Grpc.V1.KaleidoControlRegistry;

namespace Kaleido.Registry.Control.Grpc.Server.FunctionalTests;

public sealed class CentralRegistryGrpcFunctionalTests
{
    [Fact]
    public async Task Authority_RegistersHeartbeatsReadsAndDeregistersThroughGrpc()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var registrarChannel = Channel(app, TestJwtAuthentication.Bearer(
            TestTokenIssuer.App("clinic", ["registrant", "Kaleido.Registrant.clinic"])));
        using var readerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["reader"])));
        var registrar = new ProtoRegistry.KaleidoControlRegistryClient(registrarChannel);
        var reader = new ProtoRegistry.KaleidoControlRegistryClient(readerChannel);
        var mapper = new RegistryV1ProtoMapper();
        var instanceId = Guid.Parse("b64fbd42-dccc-4057-9f87-2f8d262a0b90");
        var contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
        var registration = new RegistryRegistration
        {
            Contract = contract,
            Service = new ServiceReference { Name = "clinic", Version = "1" },
            BuildVersion = "1.0.0-preview.1",
            InstanceId = instanceId,
        };
        var lease = mapper.FromWire(await registrar.RegisterAsync(mapper.ToWire(registration), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(instanceId, lease.InstanceId);
        Assert.True(lease.HeartbeatIntervalMilliseconds > 0);

        var catalog = await reader.GetCapabilitiesAsync(new RegistryReadRequest { ContractVersion = RegistryContractNames.Version },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("clinic", Assert.Single(mapper.FromWire(Assert.IsType<RegistryDocumentV1>(catalog.Document)).Services).Id.Name);
        var unchanged = await reader.GetCapabilitiesAsync(new RegistryReadRequest
        {
            ContractVersion = RegistryContractNames.Version,
            Revision = catalog.Revision,
        }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(unchanged.NotModified);
        Assert.Null(unchanged.Document);
        var availability = mapper.FromWire(Assert.IsType<RegistryAvailabilityV1>((await reader.GetAvailabilityAsync(
            new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, cancellationToken: TestContext.Current.CancellationToken)).Document));
        Assert.Equal("clinic", Assert.Single(availability.Services).Service.Name);
        var status = mapper.FromWire(Assert.IsType<RegistryStatusV1>((await reader.GetStatusAsync(
            new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, cancellationToken: TestContext.Current.CancellationToken)).Document));
        Assert.Equal(instanceId, Assert.Single(Assert.Single(status.Services).Instances).InstanceId);

        var renewal = mapper.FromWire(await registrar.HeartbeatAsync(mapper.ToWire(new RegistryHeartbeat { Contract = contract, Healthy = false }, instanceId),
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(instanceId, renewal.InstanceId);
        await registrar.DeregisterAsync(mapper.ToWire(contract, instanceId), cancellationToken: TestContext.Current.CancellationToken);
        var missing = await Assert.ThrowsAsync<RpcException>(async () => await registrar.HeartbeatAsync(
            mapper.ToWire(new RegistryHeartbeat { Contract = contract, Healthy = true }, instanceId), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Authority_DeniesUntrustedCallersAndRejectsUnsupportedVersion()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var userChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice")));
        var user = new ProtoRegistry.KaleidoControlRegistryClient(userChannel);
        var denied = await Assert.ThrowsAsync<RpcException>(async () => await user.GetCapabilitiesAsync(
            new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
        using var readerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["reader"])));
        var reader = new ProtoRegistry.KaleidoControlRegistryClient(readerChannel);
        var unsupported = await Assert.ThrowsAsync<RpcException>(async () => await reader.GetAvailabilityAsync(
            new RegistryReadRequest { ContractVersion = "2.0" }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.FailedPrecondition, unsupported.StatusCode);
        Assert.Contains(unsupported.Trailers, item => item.Key == "kaleido-error-code" && item.Value == RegistryErrorCodes.UnsupportedContractVersion);
    }

    private static WebApplication BuildHost()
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
            Assemblies = [typeof(CentralRegistryGrpcFunctionalTests).Assembly],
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

    private static GrpcChannel Channel(WebApplication app, AuthenticationHeaderValue credential) =>
        GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(credential, app.GetTestServer().CreateHandler()),
        });

    private sealed class AuthorizationHandler(AuthenticationHeaderValue credential, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = credential;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

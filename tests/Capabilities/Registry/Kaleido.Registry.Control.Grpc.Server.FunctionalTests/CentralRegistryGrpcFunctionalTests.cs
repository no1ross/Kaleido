using System.Net.Http.Headers;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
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
    public async Task Authority_ConditionsStatusAndAvailabilityWithoutReserializingReaderDocuments()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["reader"])));
        var reader = new ProtoRegistry.KaleidoControlRegistryClient(channel);
        var request = new RegistryReadRequest { ContractVersion = RegistryContractNames.Version };

        var availability = await reader.GetAvailabilityAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var status = await reader.GetStatusAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var unchangedAvailability = await reader.GetAvailabilityAsync(new RegistryReadRequest
        {
            ContractVersion = RegistryContractNames.Version,
            Revision = availability.Revision,
        }, cancellationToken: TestContext.Current.CancellationToken);
        var unchangedStatus = await reader.GetStatusAsync(new RegistryReadRequest
        {
            ContractVersion = RegistryContractNames.Version,
            Revision = status.Revision,
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(availability.Document);
        Assert.NotNull(status.Document);
        Assert.True(unchangedAvailability.NotModified);
        Assert.Null(unchangedAvailability.Document);
        Assert.True(unchangedStatus.NotModified);
        Assert.Null(unchangedStatus.Document);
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

    [Fact]
    public async Task Authority_RejectsMalformedControlWireAndUntrustedDiscoveryMetadata()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var registrarChannel = Channel(app, TestJwtAuthentication.Bearer(
            TestTokenIssuer.App("clinic", ["registrant", "Kaleido.Registrant.clinic"])));
        var registrar = new ProtoRegistry.KaleidoControlRegistryClient(registrarChannel);
        var registration = await Assert.ThrowsAsync<RpcException>(async () => await registrar.RegisterAsync(
            new RegistryRegistrationV1(), cancellationToken: TestContext.Current.CancellationToken));
        var heartbeat = await Assert.ThrowsAsync<RpcException>(async () => await registrar.HeartbeatAsync(
            new RegistryHeartbeatRequestV1 { InstanceId = "not-a-uuid" },
            cancellationToken: TestContext.Current.CancellationToken));
        var mapper = new RegistryV1ProtoMapper();
        var contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = "2.0" };
        var deregister = await Assert.ThrowsAsync<RpcException>(async () => await registrar.DeregisterAsync(
            mapper.ToWire(contract, Guid.NewGuid()), cancellationToken: TestContext.Current.CancellationToken));
        using var callerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice")));
        var caller = new ProtoRegistry.KaleidoControlRegistryClient(callerChannel);
        var metadata = await Assert.ThrowsAsync<RpcException>(async () => await caller.GetRegistryAsync(
            new RegistryReadRequest { ContractVersion = RegistryContractNames.Version },
            new Metadata { { KaleidoGrpcMetadataNames.ProcessId, "not-a-uuid" } },
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(StatusCode.InvalidArgument, registration.StatusCode);
        Assert.Equal(StatusCode.InvalidArgument, heartbeat.StatusCode);
        Assert.Equal(StatusCode.InvalidArgument, deregister.StatusCode);
        Assert.Equal(StatusCode.InvalidArgument, metadata.StatusCode);
        Assert.Contains(metadata.Trailers, item => item.Key == "kaleido-error-code"
            && item.Value == GrpcCorrelationErrorCodes.InvalidMetadata);
    }

    [Fact]
    public async Task CallerView_FiltersCapabilitiesAndPinsRevisionsWithoutChangingReaderHydration()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var mapper = new RegistryV1ProtoMapper();
        using var registrarChannel = Channel(app, TestJwtAuthentication.Bearer(
            TestTokenIssuer.App("clinic", ["registrant", "Kaleido.Registrant.clinic"])));
        await new ProtoRegistry.KaleidoControlRegistryClient(registrarChannel).RegisterAsync(
            mapper.ToWire(FilteredRegistration()), cancellationToken: TestContext.Current.CancellationToken);
        using var readerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["reader"])));
        using var clinicianChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["clinician"])));
        using var viewerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob", ["viewer"])));
        using var anonymousChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = app.GetTestServer().CreateHandler(),
        });
        var reader = new ProtoRegistry.KaleidoControlRegistryClient(readerChannel);
        var clinician = new ProtoRegistry.KaleidoControlRegistryClient(clinicianChannel);
        var viewer = new ProtoRegistry.KaleidoControlRegistryClient(viewerChannel);
        var anonymous = new ProtoRegistry.KaleidoControlRegistryClient(anonymousChannel);
        var request = new RegistryReadRequest { ContractVersion = RegistryContractNames.Version };

        var full = mapper.FromWire(Assert.IsType<RegistryDocumentV1>((await reader.GetRegistryAsync(request,
            cancellationToken: TestContext.Current.CancellationToken)).Document));
        var aliceCall = clinician.GetRegistryAsync(request,
            new Metadata { { KaleidoGrpcMetadataNames.RequestId, "origin-request" } },
            cancellationToken: TestContext.Current.CancellationToken);
        var alice = await aliceCall;
        var bob = await viewer.GetRegistryAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var guest = await anonymous.GetRegistryAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var aliceView = mapper.FromWire(Assert.IsType<RegistryDocumentV1>(alice.Document));
        var bobView = mapper.FromWire(Assert.IsType<RegistryDocumentV1>(bob.Document));
        var guestView = mapper.FromWire(Assert.IsType<RegistryDocumentV1>(guest.Document));
        var unchanged = await clinician.GetRegistryAsync(new RegistryReadRequest
        {
            ContractVersion = RegistryContractNames.Version,
            Revision = alice.Revision,
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, Assert.Single(full.Services).Queryables.Count);
        Assert.Equal(["public", "staff"], Assert.Single(aliceView.Services).Queryables.Select(source => source.Id));
        Assert.Equal(["public", "charts"], Assert.Single(bobView.Services).Queryables.Select(source => source.Id));
        Assert.Empty(Assert.Single(Assert.Single(bobView.Services).Queryables, source => source.Id == "charts").Bindings);
        Assert.Equal("visible", Assert.Single(Assert.Single(bobView.Services).Queryables, source => source.Id == "charts").Views.Single().Id);
        Assert.Equal("public", Assert.Single(Assert.Single(guestView.Services).Queryables).Id);
        Assert.NotEqual(alice.Revision, bob.Revision);
        Assert.Contains(aliceCall.GetTrailers(), item => item.Key == KaleidoGrpcMetadataNames.RequestId
            && item.Value == "origin-request");
        Assert.True(unchanged.NotModified);
        Assert.Null(unchanged.Document);
    }

    private static RegistryRegistration FilteredRegistration()
    {
        var service = new ServiceReference { Name = "clinic", Version = "1" };
        static BindingDefinition Binding() => new()
        {
            Transport = "grpc",
            Operation = "query",
            Grpc = new GrpcBindingDefinition { Service = "kaleido.queryable.v1.KaleidoQueryable", Method = "Query" },
        };
        static AccessDefinition Restricted(string role) => new()
        {
            Mode = "restricted",
            Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = [role] }],
        };
        return new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Service = service,
            BuildVersion = "1.0.0-preview.1",
            InstanceId = Guid.NewGuid(),
            Routing = [new RouteDefinition { Service = service, Transports = [new TransportRouteDefinition { Transport = "grpc" }] }],
            Queryables =
            [
                new QueryableDefinition { Id = "public", Access = new AccessDefinition { Mode = "anonymous" }, Bindings = [Binding()] },
                new QueryableDefinition { Id = "staff", Access = Restricted("clinician"), Bindings = [Binding()] },
                new QueryableDefinition
                {
                    Id = "charts", Access = Restricted("administrator"), Bindings = [Binding()],
                    Views = [new QueryableViewDefinition
                    {
                        Id = "visible", Access = Restricted("viewer"),
                        Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "object" } },
                        Bindings = [Binding()],
                    }],
                },
            ],
        };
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

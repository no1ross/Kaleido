using System.Net.Http.Headers;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Registry.Client;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Registry.Grpc.Server.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ProtoDiscovery = Kaleido.Registry.Grpc.V1.KaleidoLocalRegistryDiscovery;
using ProtoRegistry = Kaleido.Registry.Grpc.V1.KaleidoLocalRegistry;

namespace Kaleido.Registry.Grpc.Server.FunctionalTests;

public sealed class LocalRegistryGrpcFunctionalTests
{
    private static WebApplication BuildHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(LocalRegistryGrpcFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddLocalRegistryGrpcServer("registry-reader");
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoLocalRegistryGrpc();
        return app;
    }

    private static WebApplication BuildDiscoveryHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(CatalogSource).Assembly],
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Registry.Grpc.Server.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddEventing()
            .AddQueryable()
            .AddQueryableGrpcServer()
            .AddLocalRegistryGrpcServer("registry-reader")
            .AddLocalRegistryGrpcDiscovery()
            .AddInMemoryProviders();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapQueryableGrpc();
        app.MapKaleidoLocalRegistryGrpc();
        app.MapKaleidoLocalRegistryDiscoveryGrpc();
        return app;
    }

    [Fact]
    public async Task AppReader_ReceivesVersionPinnedDocumentAndConditionalRevision()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var credential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(credential, app.GetTestServer().CreateHandler()),
        });
        using var reader = new KaleidoLocalRegistryGrpcClient(channel, new ServiceReference { Name = "clinic", Version = "1" });

        var first = await reader.ReadAsync(TestContext.Current.CancellationToken);
        var second = await reader.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Same(first, second);
        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version), (first.Contract.Name, first.Contract.Version));
        Assert.Equal(("clinic", "1"), (Assert.Single(first.Services).Id.Name, first.Services[0].Id.Version));
        Assert.Empty(Assert.Single(first.Routing).Transports);
        Assert.NotNull(first.Snapshot.Revision);
        var unsupported = await Assert.ThrowsAsync<RpcException>(async () => await new ProtoRegistry.KaleidoLocalRegistryClient(channel)
            .ReadAsync(new RegistryReadRequest { ContractVersion = "2.0" }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.FailedPrecondition, unsupported.StatusCode);
        Assert.Contains(unsupported.Trailers, item => item.Key == "kaleido-error-code" && item.Value == RegistryErrorCodes.UnsupportedContractVersion);
    }

    [Fact]
    public async Task ClientRejectsMismatchedVersion_AndUntrustedCallersCannotRead()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"])),
                app.GetTestServer().CreateHandler()),
        });
        using var wrong = new KaleidoLocalRegistryGrpcClient(channel, new ServiceReference { Name = "clinic", Version = "2" });
        var mismatch = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => wrong.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, mismatch.Code);

        using var userChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice")), app.GetTestServer().CreateHandler()),
        });
        var unauthorized = await Assert.ThrowsAsync<RpcException>(async () => await new ProtoRegistry.KaleidoLocalRegistryClient(userChannel)
            .ReadAsync(new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.PermissionDenied, unauthorized.StatusCode);
        using var rejectedReader = new KaleidoLocalRegistryGrpcClient(userChannel, new ServiceReference { Name = "clinic", Version = "1" });
        var deniedRead = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => rejectedReader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal((RegistryClientErrorCodes.RequestFailed, StatusCode.PermissionDenied.ToString()), (deniedRead.Code, deniedRead.Status));
        using var anonymous = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = app.GetTestServer().CreateHandler() });
        var denied = await Assert.ThrowsAsync<RpcException>(async () => await new ProtoRegistry.KaleidoLocalRegistryClient(anonymous)
            .ReadAsync(new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.Unauthenticated, denied.StatusCode);
    }

    [Fact]
    public async Task Discovery_IsCallerFilteredWithoutChangingTheAppOnlyReadMethod()
    {
        await using var app = BuildDiscoveryHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var request = new RegistryReadRequest { ContractVersion = RegistryContractNames.Version };
        using var appReaderChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"])),
                app.GetTestServer().CreateHandler()),
        });
        using var readerChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"])),
                app.GetTestServer().CreateHandler()),
        });
        using var deniedChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob")),
                app.GetTestServer().CreateHandler()),
        });
        using var anonymousChannel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = app.GetTestServer().CreateHandler(),
        });
        var mapper = new RegistryV1ProtoMapper();
        var full = await new ProtoRegistry.KaleidoLocalRegistryClient(appReaderChannel).ReadAsync(request,
            cancellationToken: TestContext.Current.CancellationToken);
        var allowedCall = new ProtoDiscovery.KaleidoLocalRegistryDiscoveryClient(readerChannel).DiscoverAsync(request,
            new Metadata { { KaleidoGrpcMetadataNames.RequestId, "origin-request" } },
            cancellationToken: TestContext.Current.CancellationToken);
        var allowed = await allowedCall;
        var bob = await new ProtoDiscovery.KaleidoLocalRegistryDiscoveryClient(deniedChannel).DiscoverAsync(request,
            cancellationToken: TestContext.Current.CancellationToken);
        var anonymous = await new ProtoDiscovery.KaleidoLocalRegistryDiscoveryClient(anonymousChannel).DiscoverAsync(request,
            cancellationToken: TestContext.Current.CancellationToken);
        var repeated = await new ProtoDiscovery.KaleidoLocalRegistryDiscoveryClient(readerChannel).DiscoverAsync(
            new RegistryReadRequest { ContractVersion = RegistryContractNames.Version, Revision = allowed.Revision },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(nameof(CatalogSource), Assert.Single(Assert.Single(mapper.FromWire(Assert.IsType<RegistryDocumentV1>(full.Document)).Services).Queryables).Id);
        Assert.Equal(nameof(CatalogSource), Assert.Single(Assert.Single(mapper.FromWire(Assert.IsType<RegistryDocumentV1>(allowed.Document)).Services).Queryables).Id);
        Assert.Empty(mapper.FromWire(Assert.IsType<RegistryDocumentV1>(bob.Document)).Services);
        Assert.Empty(mapper.FromWire(Assert.IsType<RegistryDocumentV1>(anonymous.Document)).Services);
        Assert.NotEqual(allowed.Revision, bob.Revision);
        Assert.Contains(allowedCall.GetTrailers(), item => item.Key == KaleidoGrpcMetadataNames.RequestId
            && item.Value == "origin-request");
        Assert.True(repeated.NotModified);
        Assert.Null(repeated.Document);
        var privateRead = await Assert.ThrowsAsync<RpcException>(async () => await new ProtoRegistry.KaleidoLocalRegistryClient(readerChannel)
            .ReadAsync(request, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.PermissionDenied, privateRead.StatusCode);
        var invalidMetadata = await Assert.ThrowsAsync<RpcException>(async () => await new ProtoDiscovery.KaleidoLocalRegistryDiscoveryClient(anonymousChannel)
            .DiscoverAsync(request, new Metadata { { KaleidoGrpcMetadataNames.ProcessId, "not-a-uuid" } },
                cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.InvalidArgument, invalidMetadata.StatusCode);
        Assert.Contains(invalidMetadata.Trailers, item => item.Key == "kaleido-error-code"
            && item.Value == GrpcCorrelationErrorCodes.InvalidMetadata);
    }

    private sealed class AuthorizationHandler(AuthenticationHeaderValue credential, HttpMessageHandler inner)
        : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = credential;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

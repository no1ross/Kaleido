using System.Net.Http.Headers;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Exceptions;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Client.FunctionalTests;

public sealed class ConfiguredGrpcRegistryTargetFunctionalTests
{
    [Fact]
    public async Task ExplicitGrpcClientReadsConfiguredOriginButRejectsAnUnpublishedGrpcRoute()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        var credential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        HttpMessageHandler? handler = null;
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(ConfiguredGrpcRegistryTargetFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddLocalRegistryGrpcServer("registry-reader")
            .AddLocalRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(credential,
                    handler ?? throw new InvalidOperationException("The test server has not started.")),
            }));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoLocalRegistryGrpc();
        await app.StartAsync(TestContext.Current.CancellationToken);
        handler = app.GetTestServer().CreateHandler();
        using var scope = app.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryTargetResolver>();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            resolver.ResolveAsync("clinic", "1", ["grpc"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        await Assert.ThrowsAsync<KaleidoConfigurationException>(() => resolver.ResolveAsync("clinic", "1", ["http"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DirectResolver_RejectsGrpcRouteThatCarriesHttpDetails()
    {
        await using var authority = BuildLocalReplyHost(new LocalReply("clinic", "1", null, "mixed-grpc"));
        await authority.StartAsync(TestContext.Current.CancellationToken);
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(ConfiguredGrpcRegistryTargetFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddLocalRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
        {
            HttpHandler = authority.GetTestServer().CreateHandler(),
        }));
        await using var consumer = builder.Build();
        using var scope = consumer.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryTargetResolver>();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("clinic", "1",
            ["grpc"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
    }

    [Theory]
    [InlineData("other", "1")]
    [InlineData("clinic", "2")]
    [InlineData("clinic", "1", "different-revision")]
    public async Task DirectReader_RejectsMismatchedServiceVersionOrRevision(string service, string version, string? revision = null)
    {
        var responder = new LocalReply(service, version, revision);
        await using var app = BuildLocalReplyHost(responder);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = app.GetTestServer().CreateHandler(),
        });
        using var reader = new KaleidoLocalRegistryGrpcClient(channel, new ServiceReference { Name = "clinic", Version = "1" });

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => reader.ReadAsync(TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Theory]
    [InlineData("missing", RegistryClientErrorCodes.EmptyResponse)]
    [InlineData("unchanged", RegistryClientErrorCodes.InvalidResponse)]
    [InlineData("malformed", RegistryClientErrorCodes.InvalidResponse)]
    public async Task DirectReader_RejectsEmptyUnsolicitedConditionalAndMalformedReplies(string mode, string errorCode)
    {
        var responder = new LocalReply("clinic", "1", null, mode);
        await using var app = BuildLocalReplyHost(responder);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = app.GetTestServer().CreateHandler(),
        });
        using var reader = new KaleidoLocalRegistryGrpcClient(channel, new ServiceReference { Name = "clinic", Version = "1" });

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => reader.ReadAsync(TestContext.Current.CancellationToken));

        Assert.Equal(errorCode, failure.Code);
    }

    [Fact]
    public async Task DirectReader_ReusesVerifiedSnapshotWhenServerReturnsConditionalNotModified()
    {
        var responder = new LocalReply("clinic", "1", null);
        await using var app = BuildLocalReplyHost(responder);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = app.GetTestServer().CreateHandler(),
        });
        using var reader = new KaleidoLocalRegistryGrpcClient(channel, new ServiceReference { Name = "clinic", Version = "1" });

        var first = await reader.ReadAsync(TestContext.Current.CancellationToken);
        var second = await reader.ReadAsync(TestContext.Current.CancellationToken);

        Assert.Same(first, second);
        Assert.Collection(responder.Requests, firstRevision => Assert.Equal("", firstRevision),
            secondRevision => Assert.Equal("revision-1", secondRevision));
    }

    private static WebApplication BuildLocalReplyHost(LocalReply responder)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(responder);
        var app = builder.Build();
        app.MapGrpcService<LocalReply>();
        return app;
    }

    internal sealed class LocalReply(string service, string version, string? overrideRevision, string? mode = null)
        : KaleidoLocalRegistry.KaleidoLocalRegistryBase
    {
        public List<string> Requests { get; } = [];

        public override Task<RegistryReadReply> Read(RegistryReadRequest request, ServerCallContext context)
        {
            Requests.Add(request.Revision);
            const string revision = "revision-1";
            if (request.Revision == revision || mode == "unchanged")
            {
                return Task.FromResult(new RegistryReadReply { Revision = revision, NotModified = true });
            }
            if (mode == "missing")
            {
                return Task.FromResult(new RegistryReadReply { Revision = revision });
            }
            var id = new ServiceReferenceV1 { Name = service, Version = version };
            var document = new RegistryDocumentV1
            {
                Contract = new RegistryContractV1 { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
                Snapshot = new RegistrySnapshotV1
                {
                    GeneratedAt = mode == "malformed" ? "invalid-date" : "2026-01-01T00:00:00Z",
                    Revision = revision,
                },
                Diagnostics = new RegistryDiagnosticsV1(),
            };
            document.Services.Add(new ServiceV1 { Id = id, Availability = new AvailabilityV1 { Status = "healthy" } });
            var route = new RouteV1 { Service = id };
            if (mode == "mixed-grpc")
            {
                route.Transports.Add(new TransportRouteV1 { Transport = "grpc", Http = new HttpRouteV1 { BasePath = "/" } });
            }
            document.Routing.Add(route);
            return Task.FromResult(new RegistryReadReply { Revision = overrideRevision ?? revision, Document = document });
        }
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

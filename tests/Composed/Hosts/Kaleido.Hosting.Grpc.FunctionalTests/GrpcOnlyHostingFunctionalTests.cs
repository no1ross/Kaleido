using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Hosting.Grpc.FunctionalTests.Scenarios;
using Kaleido.Process.Grpc.V1;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ProtoDiscovery = Kaleido.Registry.Grpc.V1.KaleidoLocalRegistryDiscovery;
using ProtoProcess = Kaleido.Process.Grpc.V1.KaleidoProcess;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Hosting.Grpc.FunctionalTests;

public sealed class GrpcOnlyHostingFunctionalTests
{
    [Fact]
    public async Task ComposedGrpcOnlyHost_MapsRealCapabilitiesAndSeparatesAppFromCallerDiscovery()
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
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Hosting.Grpc.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
        })
            .AddGrpcHosting(new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader" })
            .AddInMemoryProviders();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoGrpc();
        app.MapGet("/ordinary", () => "host");
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var appChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"])));
        using var catalogReader = new KaleidoLocalRegistryGrpcClient(appChannel,
            new ServiceReference { Name = "clinic", Version = "1" });
        var catalog = await catalogReader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("grpc", Assert.Single(Assert.Single(catalog.Routing).Transports).Transport);
        Assert.Single(Assert.Single(catalog.Services).Processes);
        Assert.Single(catalog.Services[0].Queryables);

        using var userChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reviewer", "reader"])));
        var request = new ProcessExecuteRequestV1 { IdempotencyKey = Guid.NewGuid().ToString("N") };
        request.Steps.Add(new ProcessStepInputV1
        {
            StepName = nameof(ReviewOrderStep),
            InputJson = ByteString.CopyFromUtf8("{\"code\":\"one\"}"),
        });
        var executed = await new ProtoProcess.KaleidoProcessClient(userChannel).ExecuteAsync(request,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Completed", Assert.Single(executed.Result.Steps).ExecutionStatus);
        var queried = await new ProtoQueryable.KaleidoQueryableClient(userChannel).QueryAsync(
            new QueryRequestV1 { Source = nameof(CatalogSource) }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("one", JsonSerializer.Deserialize<CatalogRecord>(Assert.Single(queried.Rows).ValueJson.Span,
            JsonSerializerOptions.Web)?.Name);
        var visible = await new ProtoDiscovery.KaleidoLocalRegistryDiscoveryClient(userChannel).DiscoverAsync(
            new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(visible.Document);

        using var http = app.GetTestClient();
        using var missing = await http.GetAsync("/registry", TestContext.Current.CancellationToken);
        using var ordinary = await http.GetAsync("/ordinary", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("host", await ordinary.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static GrpcChannel Channel(WebApplication app, AuthenticationHeaderValue authorization) =>
        GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(authorization, app.GetTestServer().CreateHandler()),
        });

    private sealed class AuthorizationHandler(AuthenticationHeaderValue authorization, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = authorization;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

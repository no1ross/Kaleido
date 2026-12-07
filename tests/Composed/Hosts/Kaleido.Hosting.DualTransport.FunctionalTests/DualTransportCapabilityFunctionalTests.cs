using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios;
using Kaleido.Process.Grpc.V1;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ProtoProcess = Kaleido.Process.Grpc.V1.KaleidoProcess;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Hosting.DualTransport.FunctionalTests;

public sealed class DualTransportCapabilityFunctionalTests
{
    [Fact]
    public async Task OneHost_PublishesBothBindingsAndRunsTheSameStateAndQueryOverHttpAndGrpc()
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
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
        })
            .AddHttpHosting(new KaleidoHttpHostingOptions { LocalReaderPolicy = "registry-reader" })
            .AddGrpcHosting(new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader" })
            .AddInMemoryProviders();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleido();
        app.MapKaleidoGrpc();
        app.MapGet("/ordinary", () => "host");
        await app.StartAsync(TestContext.Current.CancellationToken);
        var appCredential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        using var appChannel = Channel(app, appCredential);
        using var grpcReader = new KaleidoLocalRegistryGrpcClient(appChannel,
            new ServiceReference { Name = "clinic", Version = "1" });
        var grpcCatalog = await grpcReader.ReadAsync(TestContext.Current.CancellationToken);
        var routing = Assert.Single(grpcCatalog.Routing);
        Assert.Equal(["grpc", "http"], routing.Transports.Select(transport => transport.Transport).OrderBy(name => name));
        var service = Assert.Single(grpcCatalog.Services);
        Assert.Contains(Assert.Single(service.Processes).Bindings, binding => binding.Transport == "grpc" && binding.Operation == "execute");
        Assert.Contains(service.Processes[0].Bindings, binding => binding.Transport == "http" && binding.Operation == "state");
        Assert.Contains(Assert.Single(service.Queryables).Bindings, binding => binding.Transport == "grpc" && binding.Operation == "query");
        Assert.Contains(service.Queryables[0].Bindings, binding => binding.Transport == "http" && binding.Operation == "query");
        using var http = app.GetTestClient();
        http.BaseAddress = new Uri("https://localhost/");
        http.DefaultRequestHeaders.Authorization = appCredential;
        using var catalogResponse = await http.GetAsync("/registry", TestContext.Current.CancellationToken);
        var httpCatalog = await catalogResponse.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options,
            TestContext.Current.CancellationToken);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(grpcCatalog, KaleidoJsonOptions.Options),
            JsonSerializer.SerializeToElement(Assert.IsType<RegistryDocument>(httpCatalog), KaleidoJsonOptions.Options)));

        var userCredential = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reviewer", "reader"]));
        http.DefaultRequestHeaders.Authorization = userCredential;
        using var executedHttp = await http.PostAsJsonAsync("/processes/steps/revieworderstep",
            new ExecuteStepRequest<ReviewOrderStep> { ProcessStep = new ReviewOrderStep { Code = "one" } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, executedHttp.StatusCode);
        var httpProcess = await executedHttp.Content.ReadFromJsonAsync<ProcessResult>(KaleidoJsonOptions.Options,
            TestContext.Current.CancellationToken);
        using var grpcChannel = Channel(app, userCredential);
        var grpcRequest = new ProcessExecuteRequestV1 { IdempotencyKey = Guid.NewGuid().ToString("N") };
        grpcRequest.Steps.Add(new ProcessStepInputV1
        {
            StepName = nameof(ReviewOrderStep),
            InputJson = ByteString.CopyFromUtf8("{\"code\":\"two\"}"),
        });
        var grpcProcess = await new ProtoProcess.KaleidoProcessClient(grpcChannel).ExecuteAsync(grpcRequest,
            cancellationToken: TestContext.Current.CancellationToken);
        var grpcState = await new ProtoProcess.KaleidoProcessClient(grpcChannel).GetStateAsync(new ProcessStateRequestV1
        {
            ProcessId = Assert.IsType<ProcessResult>(httpProcess).ProcessId.ToString("D"),
        }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(httpProcess.ProcessId.ToString("D"), grpcState.Snapshot.ProcessId);
        using var stateHttp = await http.GetAsync($"/processes/{grpcProcess.Result.ProcessId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, stateHttp.StatusCode);
        var snapshot = await stateHttp.Content.ReadFromJsonAsync<ProcessStateSnapshot>(KaleidoJsonOptions.Options,
            TestContext.Current.CancellationToken);
        Assert.Equal(grpcProcess.Result.ProcessId, Assert.IsType<ProcessStateSnapshot>(snapshot).ProcessId.ToString("D"));

        using var queriedHttp = await http.PostAsJsonAsync("/queryable/catalogsource/query", new { query = new { } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, queriedHttp.StatusCode);
        var httpQuery = await queriedHttp.Content.ReadFromJsonAsync<QueryResult<CatalogRecord>>(KaleidoJsonOptions.Options,
            TestContext.Current.CancellationToken);
        var grpcQuery = await new ProtoQueryable.KaleidoQueryableClient(grpcChannel).QueryAsync(
            new QueryRequestV1 { Source = nameof(CatalogSource) }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("one", Assert.Single(Assert.IsType<QueryResult<CatalogRecord>>(httpQuery).Results).Name);
        Assert.Equal("one", JsonSerializer.Deserialize<CatalogRecord>(Assert.Single(grpcQuery.Rows).ValueJson.Span,
            JsonSerializerOptions.Web)?.Name);
        using var ordinary = await http.GetAsync("/ordinary", TestContext.Current.CancellationToken);
        Assert.Equal("host", await ordinary.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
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

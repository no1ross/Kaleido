using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Hosting.DualTransport.FunctionalTests.CrossProtocol;
using Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios;
using Kaleido.Process.Grpc.V1;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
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
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios", StringComparison.Ordinal) == true
                || type.Namespace?.StartsWith("Kaleido.Hosting.DualTransport.FunctionalTests.CrossProtocol", StringComparison.Ordinal) == true,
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
        using var startedHttp = await http.PostAsJsonAsync("/processes/steps/beginflowstep",
            new ExecuteStepRequest<BeginFlowStep> { ProcessStep = new BeginFlowStep() },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, startedHttp.StatusCode);
        var started = Assert.IsType<ProcessResult>(await startedHttp.Content.ReadFromJsonAsync<ProcessResult>(
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(nameof(FinishFlowStep), started.RequiredStep);
        var continuation = new ProcessExecuteRequestV1
        {
            ProcessId = started.ProcessId.ToString("D"),
            IdempotencyKey = Guid.NewGuid().ToString("N"),
        };
        continuation.Steps.Add(new ProcessStepInputV1
        {
            StepName = nameof(FinishFlowStep),
            InputJson = ByteString.CopyFromUtf8("{}"),
        });
        var finished = await new ProtoProcess.KaleidoProcessClient(grpcChannel).ExecuteAsync(continuation,
            cancellationToken: TestContext.Current.CancellationToken);
        var sharedState = await http.GetFromJsonAsync<ProcessStateSnapshot>($"/processes/{started.ProcessId:D}",
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(started.ProcessId.ToString("D"), finished.Result.ProcessId);
        Assert.Equal(ProcessExecutionState.Complete, Assert.IsType<ProcessStateSnapshot>(sharedState).State);
        Assert.Equal(2, sharedState.Steps.Count(step => step.Status == StepExecutionStatus.Completed));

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

    [Fact]
    public async Task ProductionTlsAlpn_IndependentPythonUsesRealAdapters()
    {
        using var key = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        certificateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        certificateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        certificateRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        certificateRequest.CertificateExtensions.Add(names.Build());
        using var created = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12, password),
            password, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener =>
        {
            listener.Protocols = HttpProtocols.Http1AndHttp2;
            listener.UseHttps(certificate);
        }));
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy => policy.RequireAssertion(_ => false)));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(CatalogSource).Assembly],
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
        })
            .AddHttpHosting(new KaleidoHttpHostingOptions
            {
                Server = new KaleidoServerOptions { AuthorizationMode = KaleidoAuthorizationMode.None },
                LocalReaderPolicy = "registry-reader",
            })
            .AddGrpcHosting(new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader" })
            .AddInMemoryProviders();
        await using var app = builder.Build();
        app.UseAuthorization();
        app.MapKaleido();
        app.MapKaleidoGrpc();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = Assert.Single(app.Urls);
        using var grpcHandler = CertificateHandler(certificate);
        using var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = grpcHandler });
        using var http = new HttpClient(CertificateHandler(certificate)) { BaseAddress = new Uri(address) };
        using var catalog = await http.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        Assert.Equal(HttpVersion.Version11, catalog.Version);
        var request = new ProcessExecuteRequestV1();
        request.Steps.Add(new ProcessStepInputV1
        {
            StepName = nameof(ReviewOrderStep),
            InputJson = ByteString.CopyFromUtf8("{\"code\":\"TLS-1\"}"),
        });
        var process = await new ProtoProcess.KaleidoProcessClient(channel).ExecuteAsync(request,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Complete", process.Result.State);
        var query = await new ProtoQueryable.KaleidoQueryableClient(channel).QueryAsync(
            new QueryRequestV1 { Source = nameof(CatalogSource) }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("one", JsonSerializer.Deserialize<CatalogRecord>(Assert.Single(query.Rows).ValueJson.Span,
            JsonSerializerOptions.Web)?.Name);
        using var state = await http.GetAsync($"/processes/{process.Result.ProcessId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        Assert.Equal(HttpVersion.Version11, state.Version);

        if (Environment.GetEnvironmentVariable("KALEIDO_GRPC_PYTHON_SCRIPT") is { } script)
        {
            var interpreter = Environment.GetEnvironmentVariable("KALEIDO_GRPC_PYTHON")
                ?? throw new InvalidOperationException("KALEIDO_GRPC_PYTHON is required for proto interop.");
            var packages = Environment.GetEnvironmentVariable("KALEIDO_GRPC_PYTHON_PACKAGES")
                ?? throw new InvalidOperationException("KALEIDO_GRPC_PYTHON_PACKAGES is required for proto interop.");
            var start = new System.Diagnostics.ProcessStartInfo(interpreter)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(script);
            start.ArgumentList.Add(address);
            start.Environment["PYTHONPATH"] = packages;
            start.Environment["KALEIDO_GRPC_CERT"] = certificate.ExportCertificatePem();
            using var client = System.Diagnostics.Process.Start(start)
                ?? throw new InvalidOperationException("The independent Python gRPC client did not start.");
            var output = await client.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await client.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await client.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(client.ExitCode == 0, error);
            using var pythonState = await http.GetAsync($"/processes/{output.Trim()}", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, pythonState.StatusCode);
        }
    }

    private static HttpClientHandler CertificateHandler(X509Certificate2 certificate) => new()
    {
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (request, presented, _, _) =>
            request.RequestUri?.Host == IPAddress.Loopback.ToString()
            && string.Equals(presented?.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase),
    };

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

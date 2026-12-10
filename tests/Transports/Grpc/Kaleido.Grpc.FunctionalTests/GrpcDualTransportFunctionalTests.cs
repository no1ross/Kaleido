using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Net.Client;
using Kaleido.Process.Grpc.V1;
using Kaleido.Hosting.Http.FunctionalTests.Scenarios;
using Kaleido.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using GrpcQueryRequest = Kaleido.Queryable.Grpc.V1.QueryRequestV1;
using KaleidoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Grpc.FunctionalTests;

public sealed class GrpcDualTransportFunctionalTests
{
    [Fact]
    public async Task HttpAndGrpc_UseTheSameProcessAndQueryableRuntime()
    {
        var builder = CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = MapHost(builder);
        await app.StartAsync(TestContext.Current.CancellationToken);

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = app.GetTestServer().CreateHandler(),
        });
        using var http = app.GetTestClient();
        var step = new ReviewOrderStep { Code = "A-1" };
        var request = new ProcessExecuteRequestV1
        {
            Steps = { new ProcessStepInputV1
            {
                StepName = nameof(ReviewOrderStep),
                InputJson = ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(step, JsonSerializerOptions.Web)),
            } },
        };
        var grpcProcess = await new KaleidoProcess.KaleidoProcessClient(channel)
            .ExecuteAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("1", grpcProcess.Result.ServiceVersion);
        Assert.Equal(ProcessExecutionState.Complete.ToString(), grpcProcess.Result.State);
        Assert.Equal(StepExecutionStatus.Completed.ToString(), Assert.Single(grpcProcess.Result.Steps).ExecutionStatus);

        var state = await http.GetFromJsonAsync<ProcessStateSnapshot>(
            $"/processes/{grpcProcess.Result.ProcessId}", KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(Guid.Parse(grpcProcess.Result.ProcessId), Assert.IsType<ProcessStateSnapshot>(state).ProcessId);
        Assert.Equal(ProcessExecutionState.Complete, state.State);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(state.Steps).Status);

        var grpcQuery = await new KaleidoQueryable.KaleidoQueryableClient(channel)
            .QueryAsync(new GrpcQueryRequest { Source = nameof(CatalogSource) },
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("one", JsonSerializer.Deserialize<CatalogRecord>(Assert.Single(grpcQuery.Rows).ValueJson.ToByteArray(), JsonSerializerOptions.Web)?.Name);
        using var response = await http.PostAsJsonAsync("/queryable/catalogsource/query", new { query = new { } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var httpQuery = await response.Content.ReadFromJsonAsync<JsonElement>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("one", httpQuery.GetProperty("results")[0].GetProperty("name").GetString());
        Assert.Equal(httpQuery.GetProperty("totalCount").GetInt32(), grpcQuery.TotalCount);
    }

    [Fact]
    public async Task TlsListener_NegotiatesHttpAndGrpcOnOnePort()
    {
        using var key = RSA.Create(2048);
        var certificateRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        certificateRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        certificateRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        certificateRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false));
        var subjectNames = new SubjectAlternativeNameBuilder();
        subjectNames.AddIpAddress(IPAddress.Loopback);
        certificateRequest.CertificateExtensions.Add(subjectNames.Build());
        using var created = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12, password),
            password, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        var builder = CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
        {
            listen.Protocols = HttpProtocols.Http1AndHttp2;
            listen.UseHttps(certificate);
        }));
        await using var app = MapHost(builder);
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = Assert.Single(app.Urls);
        using var grpcHandler = CertificateHandler(certificate);
        using var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = grpcHandler });
        using var http = new HttpClient(CertificateHandler(certificate)) { BaseAddress = new Uri(address) };
        using var catalog = await http.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);

        var process = await new KaleidoProcess.KaleidoProcessClient(channel)
            .ExecuteAsync(new ProcessExecuteRequestV1
            {
                Steps = { new ProcessStepInputV1
                {
                    StepName = nameof(ReviewOrderStep),
                    InputJson = ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(
                        new ReviewOrderStep { Code = "TLS-1" }, JsonSerializerOptions.Web)),
                } },
            }, cancellationToken: TestContext.Current.CancellationToken);
        using var state = await http.GetAsync($"/processes/{process.Result.ProcessId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        Assert.Equal(HttpVersion.Version11, state.Version);
        var snapshot = await state.Content.ReadFromJsonAsync<ProcessStateSnapshot>(
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(Guid.Parse(process.Result.ProcessId), Assert.IsType<ProcessStateSnapshot>(snapshot).ProcessId);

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
                ?? throw new InvalidOperationException("The Python gRPC client did not start.");
            var output = await client.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var error = await client.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await client.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(client.ExitCode == 0, error);
            var pythonState = await http.GetFromJsonAsync<ProcessStateSnapshot>(
                $"/processes/{output.Trim()}", KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
            Assert.Equal(ProcessExecutionState.Complete, Assert.IsType<ProcessStateSnapshot>(pythonState).State);
        }
    }

    private static HttpClientHandler CertificateHandler(X509Certificate2 certificate) => new()
    {
        UseProxy = false,
        ServerCertificateCustomValidationCallback = (request, presented, _, _) =>
            request.RequestUri?.Host == IPAddress.Loopback.ToString()
            && string.Equals(presented?.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase),
    };

    private static WebApplicationBuilder CreateBuilder()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddGrpc();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(ReviewOrderStep).Assembly],
            TypeFilter = type => type.Namespace == typeof(ReviewOrderStep).Namespace,
        })
            .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
            .AddInMemoryProviders();
        return builder;
    }

    private static WebApplication MapHost(WebApplicationBuilder builder)
    {
        var app = builder.Build();
        app.MapKaleido();
        app.MapGrpcService<ProcessSpikeService>();
        app.MapGrpcService<QueryableSpikeService>();
        return app;
    }
}

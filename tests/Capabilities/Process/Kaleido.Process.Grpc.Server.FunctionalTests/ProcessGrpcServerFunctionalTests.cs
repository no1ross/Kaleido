using System.Net.Http.Headers;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Process.Grpc.Server.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ProtoProcess = Kaleido.Process.Grpc.V1.KaleidoProcess;

namespace Kaleido.Process.Grpc.Server.FunctionalTests;

public sealed class ProcessGrpcServerFunctionalTests
{
    [Fact]
    public async Task PublishedExecuteAndState_ReuseOneRuntimeAndOneGrpcReplay()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var readerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"])));
        using var registryReader = new KaleidoLocalRegistryGrpcClient(readerChannel,
            new ServiceReference { Name = "clinic", Version = "1" });
        var catalog = await registryReader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("grpc", Assert.Single(Assert.Single(catalog.Routing).Transports).Transport);
        var process = Assert.Single(Assert.Single(catalog.Services).Processes);
        Assert.Equal(2, process.Bindings.Count(binding => binding.Transport == "grpc"));
        using var callerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reviewer"])));
        var client = new ProtoProcess.KaleidoProcessClient(callerChannel);
        var request = new ProcessExecuteRequestV1 { IdempotencyKey = Guid.NewGuid().ToString("N") };
        request.Steps.Add(new ProcessStepInputV1
        {
            StepName = nameof(ReviewOrderStep),
            InputJson = ByteString.CopyFromUtf8("{\"code\":\"one\"}"),
        });

        var first = await client.ExecuteAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var replay = await client.ExecuteAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        var state = await client.GetStateAsync(new ProcessStateRequestV1 { ProcessId = first.Result.ProcessId },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(first.Replayed);
        Assert.True(replay.Replayed);
        Assert.Equal(first.Result.ProcessId, replay.Result.ProcessId);
        Assert.Equal("Completed", Assert.Single(first.Result.Steps).ExecutionStatus);
        Assert.Equal(first.Result.ProcessId, state.Snapshot.ProcessId);
        Assert.Equal(1, app.Services.GetRequiredService<ReviewCounter>().Calls);
    }

    [Fact]
    public async Task CallerWithoutStepRole_CannotCreateAProcess()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice")));
        var client = new ProtoProcess.KaleidoProcessClient(channel);
        var request = new ProcessExecuteRequestV1 { IdempotencyKey = Guid.NewGuid().ToString("N") };
        request.Steps.Add(new ProcessStepInputV1
        {
            StepName = nameof(ReviewOrderStep),
            InputJson = ByteString.CopyFromUtf8("{\"code\":\"one\"}"),
        });

        var denied = await Assert.ThrowsAsync<RpcException>(async () => await client.ExecuteAsync(request,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
        Assert.Equal(0, app.Services.GetRequiredService<ReviewCounter>().Calls);
    }

    private static WebApplication BuildHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        builder.Services.AddSingleton<ReviewCounter>();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(ReviewOrderStep).Assembly],
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Process.Grpc.Server.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddEventing()
            .AddProcess()
            .AddProcessGrpcServer()
            .AddLocalRegistryGrpcServer("registry-reader")
            .AddInMemoryProviders();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapProcessGrpc();
        app.MapKaleidoLocalRegistryGrpc();
        return app;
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

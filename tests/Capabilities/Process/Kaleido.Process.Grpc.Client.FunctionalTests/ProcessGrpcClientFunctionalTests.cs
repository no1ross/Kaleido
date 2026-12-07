using System.Net.Http.Headers;
using System.Security.Claims;
using Grpc.Net.Client;
using Kaleido.Observability;
using Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Client.FunctionalTests;

public sealed class ProcessGrpcClientFunctionalTests
{
    [Fact]
    public async Task PinnedClient_ExecutesReadsStateAndDoesNotRunAKeyedStepTwice()
    {
        await using var publisher = BuildPublisher();
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        var reader = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        var token = TestJwtAuthentication.Bearer(TestTokenIssuer.App("consumer", ["reviewer"])).ToString();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(token));
        builder.Services.AddSingleton<IKaleidoCorrelationContextAccessor>(new FixedCorrelationContext(new KaleidoCorrelationContext
        {
            RequestId = "origin-request",
            Origin = "mcp",
            ExecutingStepName = "CallerStep",
        }));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(ProcessGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddLocalRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(reader, publisher.GetTestServer().CreateHandler()),
            }))
            .AddProcessGrpcClients(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = publisher.GetTestServer().CreateHandler(),
            }));
        await using var consumer = builder.Build();
        using var scope = consumer.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>().GetClient("clinic", "1");
        var key = Guid.NewGuid().ToString("N");

        var first = await client.ExecuteStepAsync(new ReviewOrderStep("one"), processId: null, idempotencyKey: key,
            TestContext.Current.CancellationToken);
        var replay = await client.ExecuteStepAsync(new ReviewOrderStep("one"), processId: null, idempotencyKey: key,
            TestContext.Current.CancellationToken);
        var state = await client.GetProcessStateAsync(first.ProcessId, TestContext.Current.CancellationToken);

        Assert.Equal("1", first.ServiceVersion);
        Assert.Equal(first.ProcessId, replay.ProcessId);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(first.Steps).ExecutionStatus);
        Assert.Equal("1", Assert.IsType<ProcessStateSnapshot>(state).ServiceVersion);
        var observed = Assert.IsType<KaleidoCorrelationContext>(publisher.Services.GetRequiredService<ReviewCounter>().Observed);
        Assert.Equal(1, publisher.Services.GetRequiredService<ReviewCounter>().Calls);
        Assert.Equal("origin-request", observed.RequestId);
        Assert.Equal("mcp", observed.Origin);
        Assert.Equal("consumer", observed.CallingProcessorName);
        Assert.Equal("CallerStep", observed.CallingStepName);
        Assert.Equal("consumer", observed.CallerActor);
    }

    private static WebApplication BuildPublisher()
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
            Assemblies = [typeof(Scenarios.ReviewOrderStep).Assembly],
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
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

    private sealed record ReviewOrderStep(string Code);

    private sealed record FixedCorrelationContext(KaleidoCorrelationContext Current) : IKaleidoCorrelationContextAccessor;

    private sealed class ServiceCredentials(string token) : IKaleidoGrpcCredentials
    {
        public ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(token);

        public ValueTask<string?> CallerAuthorizationAsync(ClaimsPrincipal caller, string? inboundAuthorization,
            CancellationToken cancellationToken) => ValueTask.FromResult<string?>(inboundAuthorization);
    }

    private sealed class AuthorizationHandler(AuthenticationHeaderValue authorization, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = authorization;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

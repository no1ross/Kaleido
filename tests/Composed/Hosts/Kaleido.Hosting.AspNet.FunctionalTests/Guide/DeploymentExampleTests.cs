using System.Net;
using Kaleido.Guide.Examples.Deployment;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Hosting.AspNet.FunctionalTests.Guide;

// docs/guide/deployment.md, "MCP on several instances: one key ring", run: two instances configured as
// the guide shows share their Data Protection keys - what one protects, the other reads (#484).
public sealed class DeploymentExampleTests : IDisposable
{
    private readonly DirectoryInfo _sharedKeys = Directory.CreateTempSubdirectory("kaleido-guide-keys-");

    public void Dispose() => _sharedKeys.Delete(recursive: true);

    private ServiceProvider Instance()
    {
        var services = new ServiceCollection();
        Operations.AddSharedKeyRing(services, _sharedKeys);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [Fact]
    public async Task ReadyRoute_ExcludesAnUnhealthyDependencyFromTheGuideHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "operations",
            ServiceVersion = "1",
            Assemblies = [typeof(DeploymentExampleTests).Assembly],
            TypeFilter = _ => false,
        }).AddHttp();
        builder.Services.AddHealthChecks()
            .AddCheck("own-store", () => HealthCheckResult.Healthy(), tags: ["ready"])
            .AddCheck("dependency", () => HealthCheckResult.Unhealthy(), tags: ["dependency"]);
        await using var app = builder.Build();
        app.MapKaleido();
        Operations.MapOperations(app);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        using var all = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, all.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void TwoInstancesWithTheSharedKeyRing_ReadWhatTheOtherProtected()
    {
        using var first = Instance();
        using var second = Instance();

        var payload = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("guide").Protect("from the first instance");

        Assert.Equal("from the first instance", second.GetRequiredService<IDataProtectionProvider>().CreateProtector("guide").Unprotect(payload));
        Assert.NotEmpty(_sharedKeys.GetFiles("key-*.xml"));
    }
}

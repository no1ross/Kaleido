using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.MongoDB.FunctionalTests;

[Collection(MongoReplicaSetFixture.Collection)]
public sealed class MongoDatabaseHealthFunctionalTests(MongoReplicaSetFixture fixture)
{
    [Fact]
    public async Task EmptySelectedServiceAndRegistryDatabases_AreHealthy()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new KaleidoRegistryOptions());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:health"] = fixture.ConnectionString,
        }).Build();
        var builder = services.AddKaleido(configuration, new()
        {
            ServiceName = "health",
            ServiceVersion = "1",
            Assemblies = [typeof(MongoDatabaseHealthFunctionalTests).Assembly],
            TypeFilter = _ => false,
        });
        builder.AddMongoProviders("health", $"health_service_{Guid.NewGuid():N}")
            .AddMongoRegistryProvider(fixture.ConnectionString, $"health_registry_{Guid.NewGuid():N}");
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(
            x => x.Name is "kaleido-mongo-store" or "kaleido-registry-store", TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Equal(2, report.Entries.Count);
    }

    [Fact]
    public async Task UnreachableSelectedDatabase_FailsBoundedlyWithoutLeakingCredentials()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "health",
            ServiceVersion = "1",
            Assemblies = [typeof(MongoDatabaseHealthFunctionalTests).Assembly],
            TypeFilter = _ => false,
        });
        builder.AddMongoContextProvider("mongodb://sensitive-user:sensitive-password@127.0.0.1:1/?serverSelectionTimeoutMS=500", "unreachable");
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(
            x => x.Name == "kaleido-mongo-store", TestContext.Current.CancellationToken);
        var result = Assert.Single(report.Entries).Value;
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Null(result.Exception);
        Assert.DoesNotContain("sensitive", result.Description, StringComparison.OrdinalIgnoreCase);
    }
}

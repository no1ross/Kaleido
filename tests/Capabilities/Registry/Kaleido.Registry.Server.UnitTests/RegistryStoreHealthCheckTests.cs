using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Server.UnitTests;

public sealed class RegistryStoreHealthCheckTests : SutFixture
{
    private RegistryStoreHealthCheck CreateSut() => new();

    [Fact]
    public async Task InMemoryStoreCheck_DoesNotScanTheStore()
    {
        Assert.Equal(HealthStatus.Healthy, (await CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken)).Status);
    }
}

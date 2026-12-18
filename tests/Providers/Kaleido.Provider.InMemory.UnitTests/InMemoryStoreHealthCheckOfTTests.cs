using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.InMemory.UnitTests;

public sealed class InMemoryStoreHealthCheckOfTTests : Kaleido.UnitTests.SutFixture
{
    private static InMemoryStoreHealthCheckOfT<IProcessContextStore> CreateSut(IProcessContextStore store) => new(store);

    [Fact]
    public async Task SelectedStore_IsOnlyAnInProcessCheck()
    {
        var store = Mock.Of<IProcessContextStore>();

        var result = await CreateSut(store).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Contains("no durability", result.Description, StringComparison.Ordinal);
        Mock.Get(store).VerifyNoOtherCalls();
    }

}

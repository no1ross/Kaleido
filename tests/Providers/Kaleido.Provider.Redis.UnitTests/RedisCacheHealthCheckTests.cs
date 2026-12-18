using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.Redis.UnitTests;

public sealed class RedisCacheHealthCheckTests : Kaleido.UnitTests.SutFixture
{
    private static RedisCacheHealthCheck CreateSut(IDistributedCache cache) => new(cache);

    [Fact]
    public async Task ReadOnlyProbe_IsHealthyOnCacheMiss()
    {
        var cache = new Mock<IDistributedCache>();
        cache.Setup(x => x.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);

        var result = await CreateSut(cache.Object).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        cache.Verify(x => x.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Failure_DoesNotExposeCacheException()
    {
        var cache = new Mock<IDistributedCache>();
        cache.Setup(x => x.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret Redis endpoint"));

        var result = await CreateSut(cache.Object).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Null(result.Exception);
        Assert.DoesNotContain("secret", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallerCancellation_IsPropagated()
    {
        var cache = new Mock<IDistributedCache>();
        cache.Setup(x => x.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((_, token) => Task.FromCanceled<byte[]?>(token));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateSut(cache.Object).CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }
}

using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kaleido.Registry.Server.UnitTests;

public sealed class RegistryHybridCacheTests : SutFixture
{
    private static readonly RegistryContractDescriptor Contract = new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static RegistrySnapshot Snapshot => new() { GeneratedAt = RegistryTestData.Start };
    private readonly Mock<HybridCache> cache = new();
    private readonly KaleidoRegistryCacheOptions options = new()
    {
        KeyPrefix = "tenant:registry",
        ViewTtl = TimeSpan.FromSeconds(4),
        ViewLocalTtl = TimeSpan.FromSeconds(2),
        CapabilitiesTtl = TimeSpan.FromDays(20),
        CapabilitiesLocalTtl = TimeSpan.FromDays(5),
    };

    private RegistryHybridCache CreateSut() => new(cache.Object, options, NullLogger<RegistryHybridCache>.Instance);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AView_UsesTheConfiguredKeyAndBothLifetimes()
    {
        var expected = new RegistryView(RegistryTestData.Entry([], []), RegistryTestData.Entry([], []), new RegistryStatusDocument { Contract = Contract, Snapshot = Snapshot }, new RegistryAvailabilityDocument { Contract = Contract, Snapshot = Snapshot, AvailabilityIntervalMilliseconds = 1000 });
        cache.Setup(x => x.GetOrCreateAsync<(Func<long, CancellationToken, Task<RegistryView>>, long), RegistryView>(It.IsAny<string>(), It.IsAny<(Func<long, CancellationToken, Task<RegistryView>>, long)>(), It.IsAny<Func<(Func<long, CancellationToken, Task<RegistryView>>, long), CancellationToken, ValueTask<RegistryView>>>(), It.IsAny<HybridCacheEntryOptions>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<RegistryView>(expected));

        var result = await CreateSut().GetViewAsync((_, _) => Task.FromResult(expected), Cancel);

        Assert.Same(expected, result);
        cache.Verify(x => x.GetOrCreateAsync<(Func<long, CancellationToken, Task<RegistryView>>, long), RegistryView>("tenant:registry:view", It.IsAny<(Func<long, CancellationToken, Task<RegistryView>>, long)>(), It.IsAny<Func<(Func<long, CancellationToken, Task<RegistryView>>, long), CancellationToken, ValueTask<RegistryView>>>(),
            It.Is<HybridCacheEntryOptions>(entry => entry.Expiration == options.ViewTtl && entry.LocalCacheExpiration == options.ViewLocalTtl),
            It.IsAny<IEnumerable<string>?>(), Cancel), Times.Once);
    }

    [Fact]
    public async Task InvalidatedView_UsesANewKeySoAnOlderBuildCannotRepopulateIt()
    {
        var expected = new RegistryView(RegistryTestData.Entry([], []), RegistryTestData.Entry([], []), new RegistryStatusDocument { Contract = Contract, Snapshot = Snapshot }, new RegistryAvailabilityDocument { Contract = Contract, Snapshot = Snapshot, AvailabilityIntervalMilliseconds = 1000 });
        cache.Setup(x => x.GetOrCreateAsync<(Func<long, CancellationToken, Task<RegistryView>>, long), RegistryView>(It.IsAny<string>(), It.IsAny<(Func<long, CancellationToken, Task<RegistryView>>, long)>(), It.IsAny<Func<(Func<long, CancellationToken, Task<RegistryView>>, long), CancellationToken, ValueTask<RegistryView>>>(), It.IsAny<HybridCacheEntryOptions>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<RegistryView>(expected));
        cache.Setup(x => x.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(ValueTask.CompletedTask);
        var sut = CreateSut();

        await sut.GetViewAsync((_, _) => Task.FromResult(expected), Cancel);
        await sut.InvalidateViewAsync(Cancel);
        await sut.GetViewAsync((_, _) => Task.FromResult(expected), Cancel);

        var keys = cache.Invocations.Where(x => x.Method.Name == "GetOrCreateAsync").Select(x => (string)x.Arguments[0]).ToArray();
        Assert.Equal(2, keys.Length);
        Assert.NotEqual(keys[0], keys[1]);
        var generations = cache.Invocations.Where(x => x.Method.Name == "GetOrCreateAsync")
            .Select(x => ((Func<long, CancellationToken, Task<RegistryView>>, long))x.Arguments[1])
            .Select(state => state.Item2).ToArray();
        Assert.Equal([0L, 1L], generations);
    }

    [Fact]
    public async Task Capabilities_UseTheRevisionKeyAndConfiguredLifetimes()
    {
        var expected = RegistryTestData.Entry([], []);
        cache.Setup(x => x.GetOrCreateAsync<Func<CancellationToken, Task<RegistryDocument>>, RegistryDocument>(It.IsAny<string>(), It.IsAny<Func<CancellationToken, Task<RegistryDocument>>>(), It.IsAny<Func<Func<CancellationToken, Task<RegistryDocument>>, CancellationToken, ValueTask<RegistryDocument>>>(), It.IsAny<HybridCacheEntryOptions>(), It.IsAny<IEnumerable<string>?>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<RegistryDocument>(expected));

        var result = await CreateSut().GetCapabilitiesAsync("abc123", _ => Task.FromResult(expected), Cancel);

        Assert.Same(expected, result);
        cache.Verify(x => x.GetOrCreateAsync<Func<CancellationToken, Task<RegistryDocument>>, RegistryDocument>("tenant:registry:capabilities:abc123", It.IsAny<Func<CancellationToken, Task<RegistryDocument>>>(), It.IsAny<Func<Func<CancellationToken, Task<RegistryDocument>>, CancellationToken, ValueTask<RegistryDocument>>>(),
            It.Is<HybridCacheEntryOptions>(entry => entry.Expiration == options.CapabilitiesTtl && entry.LocalCacheExpiration == options.CapabilitiesLocalTtl),
            It.IsAny<IEnumerable<string>?>(), Cancel), Times.Once);
    }

    [Fact]
    public async Task ADistributedCacheFailure_DoesNotPreventViewInvalidation()
    {
        cache.Setup(x => x.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask(Task.FromException(new IOException("cache unavailable"))));

        await CreateSut().InvalidateViewAsync(Cancel);

        cache.Verify(x => x.RemoveAsync("tenant:registry:view", Cancel), Times.Once);
    }

    [Fact]
    public async Task ACancelledInvalidation_PropagatesCancellation()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        await cancellation.CancelAsync();
        cache.Setup(x => x.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask(Task.FromException(new OperationCanceledException(cancellation.Token))));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().InvalidateViewAsync(cancellation.Token));
    }

    [Fact]
    public async Task Refresh_InvalidatesOnlyTheMergedView()
    {
        cache.Setup(x => x.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(ValueTask.CompletedTask);

        await CreateSut().InvalidateViewAsync(Cancel);

        cache.Verify(x => x.RemoveAsync("tenant:registry:view", Cancel), Times.Once);
    }
}

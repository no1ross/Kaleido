namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoKaleidoOutboxStoreTests : Kaleido.UnitTests.SutFixture
{
    private static MongoKaleidoOutboxStore CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "outbox_validation_tests"),
            Mock.Of<IMongoOutboxIndexes>(), null!, new KaleidoServiceOptions { ServiceName = "orders" }, TimeProvider.System);

    [Fact]
    public async Task AddAsync_WithNullEvents_ThrowsBeforeWriting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.AddAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddAsync_WithNoEvents_DoesNotWriteEvenWhenCanceled()
    {
        var sut = CreateSut();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await sut.AddAsync([], cancellation.Token);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    public async Task ClaimEventsAsync_WithInvalidBatchOrLease_ReturnsNoClaimsWithoutAccessingDatabase(
        int maxCount, int leaseTicks)
    {
        var sut = CreateSut();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var claimed = await sut.ClaimEventsAsync(maxCount, TimeSpan.FromTicks(leaseTicks), cancellation.Token);

        Assert.Empty(claimed);
    }

    [Fact]
    public async Task FailEventAsync_WithNullError_ThrowsBeforeUpdating()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.FailEventAsync(Guid.NewGuid(), null, null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RecordRelayAsync_WithNullRelay_ThrowsBeforeWriting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.RecordRelayAsync(null!, TestContext.Current.CancellationToken));
    }
}

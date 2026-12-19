namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoProcessContextStoreTests : Kaleido.UnitTests.SutFixture
{
    private static MongoProcessContextStore CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "context_validation_tests"), null!,
            Mock.Of<IMongoProcessContextIndexes>());

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("  ", 1)]
    [InlineData("orders", 0)]
    [InlineData("orders", -1)]
    [InlineData("orders", 1001)]
    public async Task PurgeEndedAsync_WithInvalidScopeOrBatch_ThrowsBeforeAccessingDatabase(string? processor, int maxCount)
    {
        var sut = CreateSut();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => sut.PurgeEndedAsync(
            new ProcessStoreScope(processor!, "1"), DateTimeOffset.UtcNow, maxCount, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PurgeEndedAsync_WithCanceledToken_DoesNotAccessDatabase()
    {
        var sut = CreateSut();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.PurgeEndedAsync(
            new ProcessStoreScope("orders", "1"), DateTimeOffset.UtcNow, 1, cancellation.Token));
    }

    [Fact]
    public async Task SaveAsync_WithNullContext_ThrowsBeforeWriting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.SaveAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveAsync_WithCanceledToken_DoesNotAttemptToWrite()
    {
        var sut = CreateSut();
        var context = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "orders" };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.SaveAsync(context, cancellation.Token));
    }
}

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoOutboxIndexesTests : Kaleido.UnitTests.SutFixture
{
    private static MongoOutboxIndexes CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "outbox_index_tests"));

    [Fact]
    public async Task EnsureAsync_WithACanceledToken_DoesNotCreateIndexes()
    {
        using var sut = CreateSut();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.EnsureAsync(new CancellationToken(true)));
    }
}

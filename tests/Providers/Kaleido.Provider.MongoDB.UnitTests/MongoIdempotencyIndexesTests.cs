namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoIdempotencyIndexesTests : Kaleido.UnitTests.SutFixture
{
    private static MongoIdempotencyIndexes CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "idempotency_index_tests"));

    [Fact]
    public async Task EnsureAsync_WithACanceledToken_DoesNotCreateAnIndex()
    {
        using var sut = CreateSut();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.EnsureAsync(new CancellationToken(true)));
    }
}

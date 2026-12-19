namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoProcessContextIndexesTests : Kaleido.UnitTests.SutFixture
{
    private static MongoProcessContextIndexes CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "context_index_validation_tests"));

    [Fact]
    public async Task EnsureAsync_WithCanceledToken_DoesNotContactDatabase()
    {
        using var sut = CreateSut();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.EnsureAsync(cancellation.Token));
    }
}

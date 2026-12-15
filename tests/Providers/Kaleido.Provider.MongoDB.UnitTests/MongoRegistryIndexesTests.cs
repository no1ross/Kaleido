namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoRegistryIndexesTests : Kaleido.UnitTests.SutFixture
{
    private static MongoRegistryIndexes CreateSut() =>
        new(new MongoRegistryDatabase(new MongoKaleidoDatabase("mongodb://localhost:27017", "registry_index_tests")));

    [Fact]
    public async Task EnsureAsync_WithACanceledToken_DoesNotCreateIndexes()
    {
        using var sut = CreateSut();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.EnsureAsync(new CancellationToken(true)));
    }
}

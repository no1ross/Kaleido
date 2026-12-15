using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoProcessTransactionsTests : Kaleido.UnitTests.SutFixture
{
    private static MongoProcessTransactions CreateSut(IMongoSessionState current) =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "service"), current);

    [Fact]
    public async Task BeginAsync_WhenCanceled_DoesNotPublishASession()
    {
        var current = new Mock<IMongoSessionState>();
        var sut = CreateSut(current.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.BeginAsync(new CancellationToken(true)));

        current.Verify(x => x.Set(It.IsAny<IClientSessionHandle>()), Times.Never);
    }

    [Fact]
    public async Task BeginAsync_WhenCanceled_DoesNotReplaceAnExistingSession()
    {
        var current = new Mock<IMongoSessionState>();
        var owner = Mock.Of<IClientSessionHandle>();
        current.SetupGet(x => x.Current).Returns(owner);
        var sut = CreateSut(current.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.BeginAsync(new CancellationToken(true)));

        Assert.Same(owner, current.Object.Current);
    }
}

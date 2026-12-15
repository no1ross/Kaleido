using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoProcessTransactionTests : Kaleido.UnitTests.SutFixture
{
    private static MongoProcessTransaction CreateSut(IClientSessionHandle session, IMongoSessionState current) =>
        new(session, current);

    [Fact]
    public async Task CommitAsync_CommitsWithTheCallerTokenAndReleasesTheSession()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        using var cancellation = new CancellationTokenSource();
        session.Setup(x => x.CommitTransactionAsync(cancellation.Token)).Returns(Task.CompletedTask);
        var sut = CreateSut(session.Object, current.Object);

        await sut.CommitAsync(cancellation.Token);
        await sut.DisposeAsync();

        session.Verify(x => x.CommitTransactionAsync(cancellation.Token), Times.Once);
        session.Verify(x => x.AbortTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        session.Verify(x => x.Dispose(), Times.Once);
        current.Verify(x => x.Clear(session.Object), Times.Exactly(2));
    }

    [Fact]
    public async Task DisposeAsync_WithoutCommit_AbortsAndReleasesTheSession()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        session.Setup(x => x.AbortTransactionAsync(CancellationToken.None)).Returns(Task.CompletedTask);

        await CreateSut(session.Object, current.Object).DisposeAsync();

        session.Verify(x => x.AbortTransactionAsync(CancellationToken.None), Times.Once);
        session.Verify(x => x.Dispose(), Times.Once);
        current.Verify(x => x.Clear(session.Object), Times.Once);
    }

    [Fact]
    public async Task CommitAsync_WhenCommitFails_LeavesSessionOwnedForAbort()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        var failure = new InvalidOperationException("commit failed");
        session.Setup(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>())).Returns(Task.FromException(failure));
        session.Setup(x => x.AbortTransactionAsync(CancellationToken.None)).Returns(Task.CompletedTask);
        var sut = CreateSut(session.Object, current.Object);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => sut.CommitAsync(CancellationToken.None)));
        current.Verify(x => x.Clear(It.IsAny<IClientSessionHandle>()), Times.Never);
        await sut.DisposeAsync();

        session.Verify(x => x.AbortTransactionAsync(CancellationToken.None), Times.Once);
        session.Verify(x => x.Dispose(), Times.Once);
        current.Verify(x => x.Clear(session.Object), Times.Once);
    }

    [Fact]
    public async Task DisposeAsync_WhenAbortFails_StillReleasesAndDisposesTheSession()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        var failure = new InvalidOperationException("abort failed");
        session.Setup(x => x.AbortTransactionAsync(CancellationToken.None)).Returns(Task.FromException(failure));

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateSut(session.Object, current.Object).DisposeAsync()));

        session.Verify(x => x.Dispose(), Times.Once);
        current.Verify(x => x.Clear(session.Object), Times.Once);
    }

    [Fact]
    public async Task CommitAsync_WhenTheResultIsUnknown_RetriesOnlyTheCommit()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        var unknown = new MongoException("The commit result is unknown.");
        unknown.AddErrorLabel("UnknownTransactionCommitResult");
        session.SetupSequence(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromException(unknown))
            .Returns(Task.CompletedTask);
        var sut = CreateSut(session.Object, current.Object);

        await sut.CommitAsync(CancellationToken.None);
        await sut.DisposeAsync();

        session.Verify(x => x.CommitTransactionAsync(CancellationToken.None), Times.Exactly(2));
        session.Verify(x => x.AbortTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        current.Verify(x => x.Clear(session.Object), Times.Exactly(2));
    }

    [Fact]
    public async Task CommitAsync_WhenTheResultRemainsUnknown_DoesNotAbortAPossiblyCommittedTransition()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        var unknown = new MongoException("The commit result is unknown.");
        unknown.AddErrorLabel("UnknownTransactionCommitResult");
        session.Setup(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromException(unknown));
        var sut = CreateSut(session.Object, current.Object);

        Assert.Same(unknown, await Assert.ThrowsAsync<MongoException>(() => sut.CommitAsync(CancellationToken.None)));
        await sut.DisposeAsync();

        session.Verify(x => x.CommitTransactionAsync(CancellationToken.None), Times.Exactly(2));
        session.Verify(x => x.AbortTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        current.Verify(x => x.Clear(session.Object), Times.Once);
    }

    [Fact]
    public async Task DisposeAsync_PassesItsOwnSessionToTheOwnerForConditionalClear()
    {
        var session = new Mock<IClientSessionHandle>();
        session.SetupGet(x => x.IsInTransaction).Returns(true);
        var current = new Mock<IMongoSessionState>();
        session.Setup(x => x.AbortTransactionAsync(CancellationToken.None)).Returns(Task.CompletedTask);

        await CreateSut(session.Object, current.Object).DisposeAsync();

        current.Verify(x => x.Clear(session.Object), Times.Once);
    }
}

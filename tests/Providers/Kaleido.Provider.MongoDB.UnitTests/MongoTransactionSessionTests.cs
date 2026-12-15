using Kaleido.Exceptions;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoTransactionSessionTests : Kaleido.UnitTests.SutFixture
{
    private static MongoTransactionSession CreateSut() => new();

    [Fact]
    public void Current_IsNullUntilASessionIsSet()
    {
        Assert.Null(CreateSut().Current);
    }

    [Fact]
    public void Set_ExposesTheOwnedSessionThroughThePublicContract()
    {
        var sut = CreateSut();
        var session = Mock.Of<IClientSessionHandle>();

        sut.Set(session);

        Assert.Same(session, ((IMongoKaleidoTransaction)sut).Current);
    }

    [Fact]
    public void Set_RejectsASecondSessionWithoutReplacingTheFirst()
    {
        var sut = CreateSut();
        var original = Mock.Of<IClientSessionHandle>();
        sut.Set(original);

        var exception = Assert.Throws<KaleidoFrameworkException>(() => sut.Set(Mock.Of<IClientSessionHandle>()));

        Assert.Equal(MongoDbErrorCodes.TransactionAlreadyActive, exception.Code);
        Assert.Same(original, sut.Current);
    }

    [Fact]
    public void Clear_OnlyReleasesTheSessionThatOwnsTheScope()
    {
        var sut = CreateSut();
        var owner = Mock.Of<IClientSessionHandle>();
        sut.Set(owner);

        sut.Clear(Mock.Of<IClientSessionHandle>());
        Assert.Same(owner, sut.Current);

        sut.Clear(owner);
        Assert.Null(sut.Current);
        sut.Set(Mock.Of<IClientSessionHandle>());
        Assert.NotNull(sut.Current);
    }
}

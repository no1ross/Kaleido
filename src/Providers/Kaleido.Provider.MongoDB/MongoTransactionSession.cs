using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal interface IMongoSessionState : IMongoKaleidoTransaction
{
    void Set(IClientSessionHandle session);

    void Clear(IClientSessionHandle session);
}

internal sealed class MongoTransactionSession : IMongoSessionState
{
    public IClientSessionHandle? Current { get; private set; }

    internal void Set(IClientSessionHandle session)
    {
        if (Current is not null)
        {
            throw new KaleidoFrameworkException(MongoDbErrorCodes.TransactionAlreadyActive,
                "A MongoDB Process transition is already active in this scope.");
        }

        Current = session;
    }

    internal void Clear(IClientSessionHandle session)
    {
        if (ReferenceEquals(Current, session))
        {
            Current = null;
        }
    }

    void IMongoSessionState.Set(IClientSessionHandle session) => Set(session);

    void IMongoSessionState.Clear(IClientSessionHandle session) => Clear(session);
}

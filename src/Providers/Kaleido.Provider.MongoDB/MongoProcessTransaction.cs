using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoProcessTransaction(IClientSessionHandle session, IMongoSessionState current) : IProcessTransaction
{
    private bool _committed;
    private bool _commitUncertain;

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await session.CommitTransactionAsync(cancellationToken);
        }
        catch (MongoException exception) when (exception.HasErrorLabel("UnknownTransactionCommitResult"))
        {
            _commitUncertain = true;
            await session.CommitTransactionAsync(CancellationToken.None);
        }

        _committed = true;
        current.Clear(session);
    }

    public async ValueTask DisposeAsync()
    {
        using (session)
        {
            try
            {
                if (!_committed && !_commitUncertain && session.IsInTransaction)
                {
                    await session.AbortTransactionAsync(CancellationToken.None);
                }
            }
            finally
            {
                current.Clear(session);
            }
        }
    }
}

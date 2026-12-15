namespace Kaleido.Provider.MongoDB;

internal sealed class MongoProcessTransactions(MongoKaleidoDatabase database, IMongoSessionState current,
    IMongoOutboxIndexes? outboxIndexes = null) : IProcessTransactions
{
    public async Task<IProcessTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (outboxIndexes is not null)
        {
            await outboxIndexes.EnsureAsync(cancellationToken);
        }

        var session = await database.Client.StartSessionAsync(cancellationToken: cancellationToken);
        try
        {
            session.StartTransaction();
            current.Set(session);
            return new MongoProcessTransaction(session, current);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }
}

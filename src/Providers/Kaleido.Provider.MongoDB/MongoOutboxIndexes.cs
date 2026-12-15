using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal interface IMongoOutboxIndexes
{
    Task EnsureAsync(CancellationToken cancellationToken);
}

internal sealed class MongoOutboxIndexes(MongoKaleidoDatabase database) : IMongoOutboxIndexes, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _created;

    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _created))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_created)
            {
                return;
            }

            var events = database.Database.GetCollection<BsonDocument>("OutboxEvents");
            var due = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("isParked")
                    .Ascending("nextAttemptUtc")
                    .Ascending("leaseUntil")
                    .Ascending("occurredUtc"),
                new CreateIndexOptions { Name = "outbox_claim_due" });
            await events.Indexes.CreateOneAsync(due, cancellationToken: cancellationToken);

            var relays = database.Database.GetCollection<BsonDocument>("OutboxRelays");
            var seen = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Descending("seenUtc"),
                new CreateIndexOptions { Name = "outbox_relay_seen" });
            await relays.Indexes.CreateOneAsync(seen, cancellationToken: cancellationToken);
            Volatile.Write(ref _created, value: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

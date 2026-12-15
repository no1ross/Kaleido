using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal interface IMongoIdempotencyIndexes
{
    Task EnsureAsync(CancellationToken cancellationToken);
}

internal sealed class MongoIdempotencyIndexes(MongoKaleidoDatabase database) : IMongoIdempotencyIndexes, IDisposable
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

            var collection = database.Database.GetCollection<BsonDocument>("ProcessIdempotency");
            var index = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("ExpiresAt"),
                new CreateIndexOptions { Name = "idempotency_expiry", ExpireAfter = TimeSpan.Zero });
            await collection.Indexes.CreateOneAsync(index, cancellationToken: cancellationToken);
            Volatile.Write(ref _created, value: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal interface IMongoProcessContextIndexes
{
    Task EnsureAsync(CancellationToken cancellationToken);
}

internal sealed class MongoProcessContextIndexes(MongoKaleidoDatabase database) : IMongoProcessContextIndexes, IDisposable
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

            var collection = database.Database.GetCollection<BsonDocument>("ProcessContexts");
            var index = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("_id.processor")
                    .Ascending("_id.version")
                    .Ascending("state")
                    .Ascending("updatedUtc"),
                new CreateIndexOptions { Name = "process_ended_retention" });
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

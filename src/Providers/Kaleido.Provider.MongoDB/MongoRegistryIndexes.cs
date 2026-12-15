using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal interface IMongoRegistryIndexes
{
    Task EnsureAsync(CancellationToken cancellationToken);
}

internal sealed class MongoRegistryIndexes(MongoRegistryDatabase registryDatabase) : IMongoRegistryIndexes, IDisposable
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

            var instances = registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryInstances");
            var heartbeat = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("lastHeartbeatUtc"),
                new CreateIndexOptions { Name = "registry_instance_heartbeat" });
            await instances.Indexes.CreateOneAsync(heartbeat, cancellationToken: cancellationToken);

            var build = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("serviceKey")
                    .Ascending("serviceVersion")
                    .Ascending("buildVersion"),
                new CreateIndexOptions { Name = "registry_instance_build" });
            await instances.Indexes.CreateOneAsync(build, cancellationToken: cancellationToken);

            var registrations = registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryRegistrations");
            var capabilities = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("_id.service")
                    .Ascending("_id.version")
                    .Ascending("_id.build"),
                new CreateIndexOptions { Name = "registry_registration_build" });
            await registrations.Indexes.CreateOneAsync(capabilities, cancellationToken: cancellationToken);
            var sweep = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("inactive").Ascending("inactiveExpiresAtTicks"),
                new CreateIndexOptions { Name = "registry_inactive_sweep" });
            await registrations.Indexes.CreateOneAsync(sweep, cancellationToken: cancellationToken);
            Volatile.Write(ref _created, value: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

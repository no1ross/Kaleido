using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoDatabaseHealthCheck(IMongoDatabase database, IReadOnlyCollection<string> collections) : IHealthCheck
{
    internal const string ServiceName = "kaleido-mongo-store";
    internal const string RegistryName = "kaleido-registry-store";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            foreach (var name in collections)
            {
                var collection = database.GetCollection<BsonDocument>(name);
                var options = new FindOptions<BsonDocument, BsonDocument>
                {
                    Limit = 1,
                    Projection = Builders<BsonDocument>.Projection.Include("_id"),
                    MaxTime = TimeSpan.FromSeconds(1),
                };
                using var cursor = await collection.FindAsync(FilterDefinition<BsonDocument>.Empty, options, timeout.Token);
                _ = await cursor.MoveNextAsync(timeout.Token);
            }

            return HealthCheckResult.Healthy("The MongoDB store answers.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("The MongoDB store is unavailable.");
        }
    }
}

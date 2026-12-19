using System.Text.Json;
using System.Text.Json.Serialization;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoProcessContextStore(MongoKaleidoDatabase database, MongoTransactionSession current,
    IMongoProcessContextIndexes indexes) : IProcessContextStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly IMongoCollection<BsonDocument> _contexts = database.Database.GetCollection<BsonDocument>("ProcessContexts");

    public async Task<ProcessContext?> LoadAsync(ProcessKey key, CancellationToken cancellationToken)
    {
        var id = Id(key);
        var filter = Builders<BsonDocument>.Filter.Eq("_id", id);
        var document = current.Current is { } session
            ? await _contexts.Find(session, filter).FirstOrDefaultAsync(cancellationToken)
            : await _contexts.Find(filter).FirstOrDefaultAsync(cancellationToken);
        if (document is null)
        {
            return null;
        }

        try
        {
            var context = JsonSerializer.Deserialize<ProcessContext>(document["payload"].AsString, JsonOptions);
            if (context is null || !Equals(Id(context.Key), id) || context.Version != document["version"].AsInt64)
            {
                throw InvalidRecord();
            }

            return context;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidCastException or FormatException)
        {
            throw InvalidRecord();
        }
    }

    public async Task<ProcessContext> SaveAsync(ProcessContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var saved = context with
        {
            Version = context.Version + 1,
            CreatedUtc = context.CreatedUtc == default ? now : context.CreatedUtc,
            UpdatedUtc = context.UpdatedUtc == default ? now : context.UpdatedUtc,
        };
        var id = Id(context.Key);
        var replacement = new BsonDocument
        {
            ["_id"] = id,
            ["version"] = saved.Version,
            ["state"] = (int)saved.State,
            ["updatedUtc"] = saved.UpdatedUtc.UtcTicks,
            ["payload"] = JsonSerializer.Serialize(saved, JsonOptions),
        };
        var session = current.Current;
        if (context.Version == 0)
        {
            try
            {
                if (session is null)
                {
                    await _contexts.InsertOneAsync(replacement, cancellationToken: cancellationToken);
                }
                else
                {
                    await _contexts.InsertOneAsync(session, replacement, cancellationToken: cancellationToken);
                }
            }
            catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                throw new ProcessConcurrencyException(context.ProcessId, exception);
            }
        }
        else
        {
            var filter = Builders<BsonDocument>.Filter.Eq("_id", id)
                & Builders<BsonDocument>.Filter.Eq("version", context.Version);
            var result = session is null
                ? await _contexts.ReplaceOneAsync(filter, replacement, cancellationToken: cancellationToken)
                : await _contexts.ReplaceOneAsync(session, filter, replacement, cancellationToken: cancellationToken);
            if (result.MatchedCount != 1)
            {
                throw new ProcessConcurrencyException(context.ProcessId);
            }
        }

        return saved;
    }

    public async Task<int> PurgeEndedAsync(ProcessStoreScope scope, DateTimeOffset olderThanUtc, int maxCount,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.ProcessorName, nameof(scope));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxCount, 1000);
        cancellationToken.ThrowIfCancellationRequested();
        await indexes.EnsureAsync(cancellationToken);

        var filter = Builders<BsonDocument>.Filter.Eq("_id.processor", scope.ProcessorName)
            & Builders<BsonDocument>.Filter.Eq("_id.version", scope.ProcessorVersion ?? string.Empty)
            & Builders<BsonDocument>.Filter.In("state", [(int)ProcessExecutionState.Complete,
                (int)ProcessExecutionState.BusinessFailure])
            & Builders<BsonDocument>.Filter.Lte("updatedUtc", olderThanUtc.UtcTicks);
        var candidates = await _contexts.Find(filter)
            .Sort(Builders<BsonDocument>.Sort.Ascending("state").Ascending("updatedUtc"))
            .Limit(maxCount)
            .Project(Builders<BsonDocument>.Projection.Include("_id").Include("version"))
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return 0;
        }

        var deletes = candidates.Select(candidate => new DeleteOneModel<BsonDocument>(
            filter & Builders<BsonDocument>.Filter.Eq("_id", candidate["_id"])
                & Builders<BsonDocument>.Filter.Eq("version", candidate["version"]))).ToArray();
        var result = await _contexts.BulkWriteAsync(deletes, new BulkWriteOptions { IsOrdered = false }, cancellationToken);
        return (int)result.DeletedCount;
    }

    private static BsonDocument Id(ProcessKey key) => new()
    {
        ["processor"] = key.ProcessorName,
        ["version"] = key.ProcessorVersion ?? string.Empty,
        ["processId"] = key.ProcessId.ToString("N"),
    };

    private static KaleidoConfigurationException InvalidRecord() =>
        new(MongoDbErrorCodes.InvalidStoredRecord, "A MongoDB Process state record is invalid.");
}

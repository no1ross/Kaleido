using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoKaleidoOutboxStore(
    MongoKaleidoDatabase database,
    IMongoOutboxIndexes indexes,
    MongoTransactionSession current,
    KaleidoServiceOptions serviceOptions,
    TimeProvider time) : IKaleidoOutboxStore
{
    internal const int MaxErrorLength = 2000;
    internal static readonly TimeSpan RelayRetention = TimeSpan.FromDays(7);

    private IMongoCollection<BsonDocument> Events => database.Database.GetCollection<BsonDocument>("OutboxEvents");
    private IMongoCollection<BsonDocument> Relays => database.Database.GetCollection<BsonDocument>("OutboxRelays");
    private string Owner => serviceOptions.InstanceId.ToString("N");

    public async Task AddAsync(IReadOnlyCollection<KaleidoOutboxEvent> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return;
        }

        await indexes.EnsureAsync(cancellationToken);
        var documents = events.Select(x => new BsonDocument
        {
            ["_id"] = x.EventId.ToString("N"),
            ["eventType"] = x.EventType,
            ["serviceName"] = x.ServiceName,
            ["serviceVersion"] = x.ServiceVersion is null ? BsonNull.Value : new BsonString(x.ServiceVersion),
            ["payload"] = x.Payload,
            ["occurredUtc"] = x.OccurredUtc.UtcTicks,
            ["attempts"] = x.Attempts,
            ["nextAttemptUtc"] = x.NextAttemptUtc.UtcTicks,
            ["lastError"] = x.LastError is null ? BsonNull.Value : new BsonString(x.LastError),
            ["isParked"] = x.IsParked,
            ["leaseOwner"] = BsonNull.Value,
            ["leaseUntil"] = 0L,
        }).ToList();

        var session = current.Current;
        if (session is null)
        {
            await Events.InsertManyAsync(documents, cancellationToken: cancellationToken);
        }
        else
        {
            await Events.InsertManyAsync(session, documents, cancellationToken: cancellationToken);
        }
    }

    public async Task<IReadOnlyList<KaleidoOutboxEvent>> ClaimEventsAsync(int maxCount, TimeSpan lease, CancellationToken cancellationToken)
    {
        if (maxCount <= 0 || lease <= TimeSpan.Zero)
        {
            return [];
        }

        await indexes.EnsureAsync(cancellationToken);
        var claimed = new List<KaleidoOutboxEvent>();
        for (var i = 0; i < maxCount; i++)
        {
            var now = time.GetUtcNow().UtcTicks;
            var filter = Builders<BsonDocument>.Filter.Eq("isParked", value: false)
                & Builders<BsonDocument>.Filter.Lte("nextAttemptUtc", now)
                & Builders<BsonDocument>.Filter.Lte("leaseUntil", now);
            var update = Builders<BsonDocument>.Update.Set("leaseOwner", Owner).Set("leaseUntil", now + lease.Ticks);
            var document = await Events.FindOneAndUpdateAsync(filter, update,
                new FindOneAndUpdateOptions<BsonDocument>
                {
                    Sort = Builders<BsonDocument>.Sort.Ascending("occurredUtc").Ascending("_id"),
                    ReturnDocument = ReturnDocument.After,
                }, cancellationToken);
            if (document is null)
            {
                break;
            }

            claimed.Add(ToEvent(document));
        }

        return [.. claimed.OrderBy(x => x.OccurredUtc).ThenBy(x => x.EventId)];
    }

    public async Task CompleteEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var filter = LeasedEvent(eventId, time.GetUtcNow().UtcTicks);
        await Events.DeleteOneAsync(filter, cancellationToken);
    }

    public async Task FailEventAsync(Guid eventId, DateTimeOffset? retryAtUtc, string errorMessage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(errorMessage);
        var now = time.GetUtcNow().UtcTicks;
        var update = Builders<BsonDocument>.Update.Inc("attempts", 1)
            .Set("lastError", errorMessage.Length > MaxErrorLength ? errorMessage[..MaxErrorLength] : errorMessage)
            .Set("nextAttemptUtc", retryAtUtc?.UtcTicks ?? now)
            .Set("isParked", retryAtUtc is null)
            .Set("leaseOwner", BsonNull.Value)
            .Set("leaseUntil", 0L);
        await Events.UpdateOneAsync(LeasedEvent(eventId, now), update, cancellationToken: cancellationToken);
    }

    public async Task RecordRelayAsync(KaleidoOutboxRelay relay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relay);
        await indexes.EnsureAsync(cancellationToken);
        var seen = relay.SeenUtc.UtcTicks;
        var id = relay.InstanceId.ToString("N");
        var document = new BsonDocument
        {
            ["_id"] = id,
            ["serviceName"] = relay.ServiceName,
            ["publisher"] = relay.Publisher,
            ["seenUtc"] = seen,
        };
        await Relays.ReplaceOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id), document,
            new ReplaceOptions { IsUpsert = true }, cancellationToken);
        await Relays.DeleteManyAsync(Builders<BsonDocument>.Filter.Lt("seenUtc", seen - RelayRetention.Ticks), cancellationToken);
    }

    public async Task<KaleidoOutboxStatus> GetStatusAsync(DateTimeOffset now, int backlogMaxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(backlogMaxCount);
        var due = Builders<BsonDocument>.Filter.Eq("isParked", value: false)
            & Builders<BsonDocument>.Filter.Lte("nextAttemptUtc", now.UtcTicks);
        var lastRelay = await Relays.Find(Builders<BsonDocument>.Filter.Empty)
            .Sort(Builders<BsonDocument>.Sort.Descending("seenUtc"))
            .FirstOrDefaultAsync(cancellationToken);
        var occurred = await Events.Find(due)
            .Project(Builders<BsonDocument>.Projection.Include("occurredUtc").Exclude("_id"))
            .Limit(backlogMaxCount == int.MaxValue ? int.MaxValue : backlogMaxCount + 1)
            .ToListAsync(cancellationToken);
        long count = occurred.Count;
        if (backlogMaxCount == int.MaxValue && count == int.MaxValue &&
            await Events.Find(due).Skip(int.MaxValue).Limit(1).FirstOrDefaultAsync(cancellationToken) is not null)
        {
            count++;
        }

        return new KaleidoOutboxStatus
        {
            LastRelaySeenUtc = lastRelay is null ? null : Utc(lastRelay["seenUtc"].AsInt64),
            DueCount = count,
            OldestDueUtc = count > backlogMaxCount || count == 0 ? null : Utc(occurred.Min(x => x["occurredUtc"].AsInt64)),
        };
    }

    private FilterDefinition<BsonDocument> LeasedEvent(Guid eventId, long now) =>
        Builders<BsonDocument>.Filter.Eq("_id", eventId.ToString("N"))
        & Builders<BsonDocument>.Filter.Eq("leaseOwner", Owner)
        & Builders<BsonDocument>.Filter.Gt("leaseUntil", now);

    private static KaleidoOutboxEvent ToEvent(BsonDocument document) => new()
    {
        EventId = Guid.ParseExact(document["_id"].AsString, "N"),
        EventType = document["eventType"].AsString,
        ServiceName = document["serviceName"].AsString,
        ServiceVersion = document["serviceVersion"].IsBsonNull ? null : document["serviceVersion"].AsString,
        Payload = document["payload"].AsString,
        OccurredUtc = Utc(document["occurredUtc"].AsInt64),
        Attempts = document["attempts"].AsInt32,
        NextAttemptUtc = Utc(document["nextAttemptUtc"].AsInt64),
        LastError = document["lastError"].IsBsonNull ? null : document["lastError"].AsString,
        IsParked = document["isParked"].AsBoolean,
    };

    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);
}

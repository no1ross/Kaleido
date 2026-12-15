using System.Globalization;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoProcessIdempotencyStore(MongoKaleidoDatabase database, IMongoIdempotencyIndexes indexes, TimeProvider time)
    : IProcessIdempotencyStore
{
    private readonly IMongoCollection<BsonDocument> _collection = database.Database.GetCollection<BsonDocument>("ProcessIdempotency");

    public async Task<IdempotencyRecord?> AdmitAsync(IdempotencyRecord admission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(admission);
        if (admission.State != IdempotencyState.InProgress || admission.Replay is not null)
        {
            throw new ArgumentException("An admission must be in progress without a replay.", nameof(admission));
        }

        await indexes.EnsureAsync(cancellationToken);
        var replacement = new BsonDocument
        {
            ["_id"] = admission.Key,
            ["ProcessorName"] = admission.ProcessorName,
            ["ProcessorVersion"] = admission.ProcessorVersion is null ? BsonNull.Value : new BsonString(admission.ProcessorVersion),
            ["AdmissionId"] = admission.AdmissionId.ToString("D", CultureInfo.InvariantCulture),
            ["RequestHash"] = admission.RequestHash,
            ["State"] = (int)admission.State,
            ["LeaseUntilUtc"] = admission.LeaseUntilUtc.UtcTicks,
            ["ExpiresUtc"] = admission.ExpiresUtc.UtcTicks,
            ["ExpiresAt"] = ExpiryDate(admission.ExpiresUtc),
            ["ReplayFormat"] = BsonNull.Value,
            ["ReplayPayload"] = BsonNull.Value,
        };

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nowTicks = time.GetUtcNow().UtcTicks;
            var filter = Builders<BsonDocument>.Filter.Eq("_id", admission.Key)
                & Builders<BsonDocument>.Filter.Lte("ExpiresUtc", nowTicks);
            try
            {
                await _collection.ReplaceOneAsync(filter, replacement, new ReplaceOptions { IsUpsert = true }, cancellationToken);
                return null;
            }
            catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                var existing = await _collection.Find(Builders<BsonDocument>.Filter.Eq("_id", admission.Key))
                    .FirstOrDefaultAsync(cancellationToken);
                if (existing is null)
                {
                    continue;
                }

                var record = ToRecord(existing);
                if (record.ExpiresUtc.UtcTicks <= time.GetUtcNow().UtcTicks)
                {
                    continue;
                }

                return record;
            }
        }
    }

    public async Task<bool> CompleteAsync(IdempotencyRecord result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.State is not (IdempotencyState.Completed or IdempotencyState.OutcomeUnknown)
            || (result.State == IdempotencyState.Completed) != (result.Replay is not null))
        {
            throw new ArgumentException("A completed result requires a replay; an unknown outcome has none.", nameof(result));
        }

        var filter = FencedFilter(result.Key, result.AdmissionId);
        var update = Builders<BsonDocument>.Update
            .Set("State", (int)result.State)
            .Set("LeaseUntilUtc", result.LeaseUntilUtc.UtcTicks)
            .Set("ExpiresUtc", result.ExpiresUtc.UtcTicks)
            .Set("ExpiresAt", ExpiryDate(result.ExpiresUtc))
            .Set("ReplayFormat", result.Replay is null ? (BsonValue)BsonNull.Value : new BsonString(result.Replay.Format))
            .Set("ReplayPayload", result.Replay is null ? (BsonValue)BsonNull.Value : new BsonBinaryData(result.Replay.Payload));
        var updated = await _collection.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return updated.MatchedCount == 1;
    }

    public async Task<bool> ReleaseAsync(string key, Guid admissionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        var deleted = await _collection.DeleteOneAsync(FencedFilter(key, admissionId), cancellationToken);
        return deleted.DeletedCount == 1;
    }

    private FilterDefinition<BsonDocument> FencedFilter(string key, Guid admissionId) =>
        Builders<BsonDocument>.Filter.Eq("_id", key)
        & Builders<BsonDocument>.Filter.Eq("AdmissionId", admissionId.ToString("D", CultureInfo.InvariantCulture))
        & Builders<BsonDocument>.Filter.Eq("State", (int)IdempotencyState.InProgress)
        & Builders<BsonDocument>.Filter.Gt("ExpiresUtc", time.GetUtcNow().UtcTicks);

    private static BsonDateTime ExpiryDate(DateTimeOffset expiry) =>
        new(((expiry.UtcTicks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond) + 1);

    private static IdempotencyRecord ToRecord(BsonDocument document)
    {
        var key = RequiredString(document, "_id");
        var processorName = RequiredString(document, "ProcessorName");
        var processorVersion = OptionalString(document, "ProcessorVersion");
        var admissionText = RequiredString(document, "AdmissionId");
        if (!Guid.TryParseExact(admissionText, "D", out var admissionId))
        {
            throw InvalidRecord();
        }

        var hash = RequiredString(document, "RequestHash");
        var stateValue = RequiredInt32(document, "State");
        if (!Enum.IsDefined((IdempotencyState)stateValue))
        {
            throw InvalidRecord();
        }

        var state = (IdempotencyState)stateValue;
        var lease = RequiredTimestamp(document, "LeaseUntilUtc");
        var expiry = RequiredTimestamp(document, "ExpiresUtc");
        if (!document.TryGetValue("ExpiresAt", out var expiresAt) || !expiresAt.IsBsonDateTime)
        {
            throw InvalidRecord();
        }

        var format = OptionalString(document, "ReplayFormat");
        var payload = OptionalPayload(document);
        if (!ValidReplay(state, format, payload))
        {
            throw InvalidRecord();
        }

        return new IdempotencyRecord
        {
            Key = key,
            ProcessorName = processorName,
            ProcessorVersion = processorVersion,
            AdmissionId = admissionId,
            RequestHash = hash,
            State = state,
            LeaseUntilUtc = lease,
            ExpiresUtc = expiry,
            Replay = format is null || payload is null ? null : new IdempotencyReplay(format, payload),
        };
    }

    private static bool ValidReplay(IdempotencyState state, string? format, byte[]? payload) =>
        state == IdempotencyState.Completed
            ? !string.IsNullOrWhiteSpace(format) && payload is not null
            : format is null && payload is null;

    private static string RequiredString(BsonDocument document, string field)
    {
        var value = OptionalString(document, field);
        return value ?? throw InvalidRecord();
    }

    private static string? OptionalString(BsonDocument document, string field)
    {
        if (!document.TryGetValue(field, out var value) || value.IsBsonNull)
        {
            return null;
        }

        return value.IsString ? value.AsString : throw InvalidRecord();
    }

    private static int RequiredInt32(BsonDocument document, string field) =>
        document.TryGetValue(field, out var value) && value.IsInt32 ? value.AsInt32 : throw InvalidRecord();

    private static DateTimeOffset RequiredTimestamp(BsonDocument document, string field)
    {
        if (!document.TryGetValue(field, out var value) || !value.IsInt64
            || value.AsInt64 < DateTime.MinValue.Ticks || value.AsInt64 > DateTime.MaxValue.Ticks)
        {
            throw InvalidRecord();
        }

        return new DateTimeOffset(value.AsInt64, TimeSpan.Zero);
    }

    private static byte[]? OptionalPayload(BsonDocument document)
    {
        if (!document.TryGetValue("ReplayPayload", out var value) || value.IsBsonNull)
        {
            return null;
        }

        return value.IsBsonBinaryData ? value.AsBsonBinaryData.Bytes : throw InvalidRecord();
    }

    private static KaleidoConfigurationException InvalidRecord() =>
        new(MongoDbErrorCodes.InvalidStoredRecord, "A MongoDB idempotency record is invalid.");
}

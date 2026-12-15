using System.Text.Json;
using System.Text.Json.Serialization;
using Kaleido.Contracts.Registry.V1;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoKaleidoRegistryStore(MongoRegistryDatabase registryDatabase, IMongoRegistryIndexes indexes,
    KaleidoRegistryOptions options, TimeProvider time) : IKaleidoRegistryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private IMongoCollection<BsonDocument> Registrations => registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryRegistrations");
    private IMongoCollection<BsonDocument> RetiredBuilds => registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryRetiredBuilds");
    private IMongoCollection<BsonDocument> Instances => registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryInstances");
    private IMongoCollection<BsonDocument> CurrentVersions => registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryCurrentVersions");
    private IMongoCollection<BsonDocument> Watch => registryDatabase.Value.Database.GetCollection<BsonDocument>("RegistryWatch");

    public async Task AddRegistrationAsync(RegistryRegistrationRecord registration, RegistryDocument capabilities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(capabilities);
        await indexes.EnsureAsync(cancellationToken);

        var document = new BsonDocument
        {
            ["_id"] = RegistrationId(registration.ServiceName, registration.ServiceVersion, registration.BuildVersion),
            ["serviceName"] = registration.ServiceName,
            ["serviceVersion"] = registration.ServiceVersion,
            ["buildVersion"] = registration.BuildVersion,
            ["registeredUtc"] = registration.RegisteredUtc.UtcTicks,
            ["capabilities"] = JsonSerializer.Serialize(capabilities, JsonOptions),
            ["inactive"] = false,
            ["instanceEpoch"] = 0L,
        };
        try
        {
            await Registrations.InsertOneAsync(document, cancellationToken: cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            await ReactivateAsync(registration.ServiceName, registration.ServiceVersion, registration.BuildVersion, cancellationToken);
        }
    }

    public async Task SaveInstanceAsync(RegistryInstanceRecord instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        await indexes.EnsureAsync(cancellationToken);
        var id = Id(instance.InstanceId);
        var document = new BsonDocument
        {
            ["_id"] = id,
            ["serviceKey"] = Key(instance.ServiceName),
            ["serviceName"] = instance.ServiceName,
            ["serviceVersion"] = instance.ServiceVersion,
            ["buildVersion"] = instance.BuildVersion,
            ["healthy"] = instance.Healthy,
            ["registeredUtc"] = instance.RegisteredUtc.UtcTicks,
            ["lastHeartbeatUtc"] = instance.LastHeartbeatUtc.UtcTicks,
        };
        await Instances.ReplaceOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id), document,
            new ReplaceOptions { IsUpsert = true }, cancellationToken);
        if (!await ReactivateAsync(instance.ServiceName, instance.ServiceVersion, instance.BuildVersion, cancellationToken)
            && await WasRetiredAsync(instance.ServiceName, instance.ServiceVersion, instance.BuildVersion, cancellationToken))
        {
            await Instances.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id)
                & Builders<BsonDocument>.Filter.Eq("lastHeartbeatUtc", instance.LastHeartbeatUtc.UtcTicks), cancellationToken);
            throw new KaleidoFrameworkException(MongoDbErrorCodes.RegistrationExpired,
                "The retired MongoDB Registry build requires a fresh registration before this instance can join.");
        }
    }

    public async Task<RegistryInstanceChange> RenewInstanceAsync(Guid instanceId, DateTimeOffset heartbeatUtc, bool healthy,
        IReadOnlyCollection<string>? allowedServices, CancellationToken cancellationToken)
    {
        var instance = await Instances.FindOneAndUpdateAsync(InstanceFilter(instanceId, allowedServices),
            Builders<BsonDocument>.Update.Set("lastHeartbeatUtc", heartbeatUtc.UtcTicks).Set("healthy", healthy),
            new FindOneAndUpdateOptions<BsonDocument> { ReturnDocument = ReturnDocument.After }, cancellationToken);
        if (instance is null)
        {
            return await RefusedAsync(instanceId, cancellationToken);
        }

        if (!await ReactivateAsync(instance["serviceName"].AsString, instance["serviceVersion"].AsString,
                instance["buildVersion"].AsString, cancellationToken)
            && await WasRetiredAsync(instance["serviceName"].AsString, instance["serviceVersion"].AsString,
                instance["buildVersion"].AsString, cancellationToken))
        {
            await Instances.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", Id(instanceId)), cancellationToken);
            return RegistryInstanceChange.Unknown;
        }

        return RegistryInstanceChange.Done;
    }

    public async Task<RegistryInstanceChange> RemoveInstanceAsync(Guid instanceId, IReadOnlyCollection<string>? allowedServices,
        CancellationToken cancellationToken)
    {
        var changed = await Instances.DeleteOneAsync(InstanceFilter(instanceId, allowedServices), cancellationToken);
        return changed.DeletedCount > 0 ? RegistryInstanceChange.Done : await RefusedAsync(instanceId, cancellationToken);
    }

    public async Task<int> RemoveInstancesSeenBeforeAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken)
    {
        await indexes.EnsureAsync(cancellationToken);
        var expired = Builders<BsonDocument>.Filter.Eq("inactive", value: true)
            & Builders<BsonDocument>.Filter.Lte("inactiveExpiresAtTicks", time.GetUtcNow().UtcTicks);
        foreach (var registration in await Registrations.Find(expired).ToListAsync(cancellationToken))
        {
            var id = registration["_id"].AsBsonDocument;
            await RetireAsync(id, cancellationToken);
            await Registrations.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id) & expired, cancellationToken);
        }
        var removed = await Instances.DeleteManyAsync(Builders<BsonDocument>.Filter.Lt("lastHeartbeatUtc", cutoffUtc.UtcTicks), cancellationToken);
        var registrations = await Registrations.Find(Builders<BsonDocument>.Filter.Ne("inactive", value: true)).ToListAsync(cancellationToken);
        foreach (var registration in registrations)
        {
            var id = registration["_id"].AsBsonDocument;
            var instanceFilter = Builders<BsonDocument>.Filter.Eq("serviceKey", id["service"].AsString)
                & Builders<BsonDocument>.Filter.Eq("serviceVersion", id["version"].AsString)
                & Builders<BsonDocument>.Filter.Eq("buildVersion", id["build"].AsString);
            if (!await Instances.Find(instanceFilter).AnyAsync(cancellationToken))
            {
                var epoch = registration["instanceEpoch"].AsInt64;
                var inactive = Builders<BsonDocument>.Filter.Eq("_id", id)
                    & Builders<BsonDocument>.Filter.Eq("instanceEpoch", epoch)
                    & Builders<BsonDocument>.Filter.Eq("inactive", value: false);
                var expires = time.GetUtcNow().Add(options.Retention);
                await Registrations.UpdateOneAsync(inactive,
                    Builders<BsonDocument>.Update.Set("inactive", value: true)
                        .Set("inactiveExpiresAtTicks", expires.UtcTicks),
                    cancellationToken: cancellationToken);
            }
        }

        return checked((int)removed.DeletedCount);
    }

    public async Task<string> GetOrSetCurrentVersionAsync(string serviceName, string serviceVersion, CancellationToken cancellationToken)
    {
        var key = Key(serviceName);
        try
        {
            await CurrentVersions.InsertOneAsync(new BsonDocument
            {
                ["_id"] = key,
                ["serviceName"] = serviceName,
                ["serviceVersion"] = serviceVersion,
            }, cancellationToken: cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
        }

        var current = await CurrentVersions.Find(Builders<BsonDocument>.Filter.Eq("_id", key))
            .FirstAsync(cancellationToken);
        return current["serviceVersion"].AsString;
    }

    public async Task<DateTimeOffset> TouchWatchAsync(DateTimeOffset nowUtc, TimeSpan lease, CancellationToken cancellationToken)
    {
        const string id = "watch";
        var filter = Builders<BsonDocument>.Filter.Eq("_id", id);
        var now = nowUtc.UtcTicks;
        try
        {
            await Watch.UpdateOneAsync(filter,
                Builders<BsonDocument>.Update.SetOnInsert("resumedUtc", now).SetOnInsert("lastSeenUtc", now),
                new UpdateOptions { IsUpsert = true }, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
        }

        var stage = new BsonDocument("$set", new BsonDocument
        {
            ["resumedUtc"] = new BsonDocument("$cond", new BsonArray
            {
                new BsonDocument("$lt", new BsonArray { "$lastSeenUtc", now - lease.Ticks }),
                now,
                "$resumedUtc",
            }),
            ["lastSeenUtc"] = new BsonDocument("$max", new BsonArray { "$lastSeenUtc", now }),
        });
        var pipeline = PipelineDefinition<BsonDocument, BsonDocument>.Create([stage]);
        var update = Builders<BsonDocument>.Update.Pipeline(pipeline);
        var watch = await Watch.FindOneAndUpdateAsync(filter, update,
            new FindOneAndUpdateOptions<BsonDocument> { ReturnDocument = ReturnDocument.After }, cancellationToken);
        return Utc(watch["resumedUtc"].AsInt64);
    }

    public async Task<RegistryStoreContents> ReadAsync(CancellationToken cancellationToken)
    {
        await indexes.EnsureAsync(cancellationToken);
        var registrations = await Registrations.Find(Builders<BsonDocument>.Filter.Ne("inactive", value: true)).ToListAsync(cancellationToken);
        var instances = await Instances.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync(cancellationToken);
        var versions = await CurrentVersions.Find(Builders<BsonDocument>.Filter.Empty).ToListAsync(cancellationToken);
        var watch = await Watch.Find(Builders<BsonDocument>.Filter.Eq("_id", "watch")).FirstOrDefaultAsync(cancellationToken);

        RegistryStoreContents? contents = null;
        try
        {
            contents = new RegistryStoreContents
            {
                Registrations = [.. registrations.Select(x => new RegistryRegistrationRecord
                {
                    ServiceName = x["serviceName"].AsString,
                    ServiceVersion = x["serviceVersion"].AsString,
                    BuildVersion = x["buildVersion"].AsString,
                    RegisteredUtc = Utc(x["registeredUtc"].AsInt64),
                })],
                Instances = [.. instances.Select(x => new RegistryInstanceRecord
                {
                    InstanceId = Guid.ParseExact(x["_id"].AsString, "N"),
                    ServiceName = x["serviceName"].AsString,
                    ServiceVersion = x["serviceVersion"].AsString,
                    BuildVersion = x["buildVersion"].AsString,
                    Healthy = x["healthy"].AsBoolean,
                    RegisteredUtc = Utc(x["registeredUtc"].AsInt64),
                    LastHeartbeatUtc = Utc(x["lastHeartbeatUtc"].AsInt64),
                })],
                CurrentVersions = versions.ToDictionary(x => x["serviceName"].AsString,
                    x => x["serviceVersion"].AsString, StringComparer.OrdinalIgnoreCase),
                WatchResumedUtc = watch is null ? null : Utc(watch["resumedUtc"].AsInt64),
            };
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidCastException or FormatException or OverflowException)
        {
            contents = null;
        }

        return contents ?? throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidStoredRecord,
            "A stored MongoDB Registry record is invalid.");
    }

    public async Task<IReadOnlyDictionary<string, RegistryDocument>> GetCapabilitiesAsync(string serviceName, string serviceVersion,
        IReadOnlyCollection<string> buildVersions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buildVersions);
        if (buildVersions.Count == 0)
        {
            return new Dictionary<string, RegistryDocument>(StringComparer.Ordinal);
        }

        await indexes.EnsureAsync(cancellationToken);
        var filter = Builders<BsonDocument>.Filter.Eq("_id.service", Key(serviceName))
            & Builders<BsonDocument>.Filter.Eq("_id.version", serviceVersion)
            & Builders<BsonDocument>.Filter.In("_id.build", buildVersions)
            & Builders<BsonDocument>.Filter.Ne("inactive", value: true);
        var registrations = await Registrations.Find(filter).ToListAsync(cancellationToken);
        return registrations.ToDictionary(x => x["buildVersion"].AsString,
            x => DeserializeCapabilities(x["capabilities"].AsString), StringComparer.Ordinal);
    }

    private static RegistryDocument DeserializeCapabilities(string payload)
    {
        RegistryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<RegistryDocument>(payload, JsonOptions);
        }
        catch (JsonException)
        {
            document = null;
        }

        if (document?.Contract is not { Name: RegistryContractNames.Registry, Version: RegistryContractNames.Version })
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidStoredRecord, "The stored MongoDB registry document has an invalid contract.");
        }

        return document;
    }

    private async Task RetireAsync(BsonDocument id, CancellationToken cancellationToken)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("_id", id);
        try
        {
            await RetiredBuilds.UpdateOneAsync(filter,
                Builders<BsonDocument>.Update.SetOnInsert("retiredUtc", time.GetUtcNow().UtcTicks),
                new UpdateOptions { IsUpsert = true }, cancellationToken);
        }
        catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            await RetiredBuilds.Find(filter).AnyAsync(cancellationToken);
        }
    }

    private async Task<bool> ReactivateAsync(string serviceName, string serviceVersion, string buildVersion, CancellationToken cancellationToken)
    {
        var result = await Registrations.UpdateOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", RegistrationId(serviceName, serviceVersion, buildVersion)),
            Builders<BsonDocument>.Update.Set("inactive", value: false)
                .Unset("inactiveExpiresAtTicks").Inc("instanceEpoch", 1L),
            cancellationToken: cancellationToken);
        return result.MatchedCount > 0;
    }

    private async Task<bool> WasRetiredAsync(string serviceName, string serviceVersion, string buildVersion, CancellationToken cancellationToken) =>
        await RetiredBuilds.Find(Builders<BsonDocument>.Filter.Eq("_id", RegistrationId(serviceName, serviceVersion, buildVersion)))
            .AnyAsync(cancellationToken);

    private static FilterDefinition<BsonDocument> InstanceFilter(Guid instanceId, IReadOnlyCollection<string>? allowedServices)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("_id", Id(instanceId));
        return allowedServices is null ? filter : filter & Builders<BsonDocument>.Filter.In("serviceKey", allowedServices.Select(Key));
    }

    private async Task<RegistryInstanceChange> RefusedAsync(Guid instanceId, CancellationToken cancellationToken) =>
        await Instances.Find(Builders<BsonDocument>.Filter.Eq("_id", Id(instanceId))).AnyAsync(cancellationToken)
            ? RegistryInstanceChange.NotAllowed
            : RegistryInstanceChange.Unknown;

    private static BsonDocument RegistrationId(string serviceName, string serviceVersion, string buildVersion) => new()
    {
        ["service"] = Key(serviceName),
        ["version"] = serviceVersion,
        ["build"] = buildVersion,
    };

    private static string Key(string serviceName) => serviceName.ToLowerInvariant();
    private static string Id(Guid instanceId) => instanceId.ToString("N");
    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);
}

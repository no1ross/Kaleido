using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Registry.Server.UnitTests;
using MongoDB.Bson;
using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Provider.MongoDB.FunctionalTests;

[Collection(MongoReplicaSetFixture.Collection)]
public sealed class MongoRegistryStoreConformanceTests(MongoReplicaSetFixture fixture) : IKaleidoRegistryStoreTests, IDisposable
{
    private readonly ServiceProvider _provider = fixture.BuildProvider($"registry_{Guid.NewGuid():N}", registry: true);
    private readonly List<IServiceScope> _scopes = [];

    [Fact]
    public async Task FreshAuthority_HasNoStoredRegistrationsOrCurrentVersions()
    {
        var contents = await CreateStore().ReadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(contents.Registrations);
        Assert.Empty(contents.Instances);
        Assert.Empty(contents.CurrentVersions);
    }

    [Fact]
    public async Task ANewAuthorityProvider_RetainsRegistrationsAndCurrentVersion()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = DateTimeOffset.UtcNow,
        };
        var document = Document("orders", "2");
        using (var original = fixture.BuildProvider(database, registry: true))
        using (var scope = original.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
            await store.AddRegistrationAsync(registration, document, TestContext.Current.CancellationToken);
            Assert.Equal("2", await store.GetOrSetCurrentVersionAsync("orders", "2", TestContext.Current.CancellationToken));
        }

        using var restarted = fixture.BuildProvider(database, registry: true);
        using var reader = restarted.CreateScope();
        var restored = reader.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
        var contents = await restored.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(registration, Assert.Single(contents.Registrations));
        Assert.Equal("2", contents.CurrentVersions["ORDERS"]);
        var capabilities = await restored.GetCapabilitiesAsync("orders", "2", [registration.BuildVersion], TestContext.Current.CancellationToken);
        Assert.Equal(document.Contract, Assert.Single(capabilities).Value.Contract);
    }

    [Fact]
    public async Task InvalidStoredCapabilities_FailClosedWithoutPublishingARegistry()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        var registrations = new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("RegistryRegistrations");
        await registrations.InsertOneAsync(new BsonDocument
        {
            ["_id"] = new BsonDocument { ["service"] = "orders", ["version"] = "1", ["build"] = "bad" },
            ["serviceName"] = "orders",
            ["serviceVersion"] = "1",
            ["buildVersion"] = "bad",
            ["registeredUtc"] = DateTimeOffset.UtcNow.UtcTicks,
            ["capabilities"] = "not a registry document",
        }, cancellationToken: TestContext.Current.CancellationToken);

        using var provider = fixture.BuildProvider(database, registry: true);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
        var exception = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            store.GetCapabilitiesAsync("orders", "1", ["bad"], TestContext.Current.CancellationToken));

        Assert.Equal(MongoDbErrorCodes.InvalidStoredRecord, exception.Code);
    }

    [Fact]
    public async Task InvalidStoredInstance_FailsClosedWithoutReturningPartialAuthorityState()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("RegistryInstances")
            .InsertOneAsync(new BsonDocument { ["_id"] = Guid.NewGuid().ToString("N") },
                cancellationToken: TestContext.Current.CancellationToken);
        using var provider = fixture.BuildProvider(database, registry: true);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();

        var exception = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            store.ReadAsync(TestContext.Current.CancellationToken));

        Assert.Equal(MongoDbErrorCodes.InvalidStoredRecord, exception.Code);
    }

    [Fact]
    public async Task RegistryStore_CreatesIndexesForHeartbeatAndBuildQueries()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database, registry: true);
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>()
            .ReadAsync(TestContext.Current.CancellationToken);
        var mongo = new MongoClient(fixture.ConnectionString).GetDatabase(database);
        using var instanceCursor = await mongo.GetCollection<BsonDocument>("RegistryInstances")
            .Indexes.ListAsync(TestContext.Current.CancellationToken);
        var instanceNames = (await instanceCursor.ToListAsync(TestContext.Current.CancellationToken))
            .Select(x => x["name"].AsString).ToArray();
        Assert.Contains("registry_instance_heartbeat", instanceNames);
        Assert.Contains("registry_instance_build", instanceNames);
        using var registrationCursor = await mongo.GetCollection<BsonDocument>("RegistryRegistrations")
            .Indexes.ListAsync(TestContext.Current.CancellationToken);
        var registrationNames = (await registrationCursor.ToListAsync(TestContext.Current.CancellationToken))
            .Select(x => x["name"].AsString).ToArray();
        Assert.Contains("registry_registration_build", registrationNames);
        Assert.Contains("registry_inactive_sweep", registrationNames);
    }

    [Fact]
    public async Task ANewInstanceAfterASweep_StillFindsItsRegisteredBuild()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database, registry: true);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
        var now = DateTimeOffset.UtcNow;
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = now.AddHours(-2),
        };
        await store.AddRegistrationAsync(registration, Document("orders", "2"), TestContext.Current.CancellationToken);
        await store.SaveInstanceAsync(new RegistryInstanceRecord
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = now.AddHours(-2),
            LastHeartbeatUtc = now.AddHours(-2),
        }, TestContext.Current.CancellationToken);
        Assert.Equal(1, await store.RemoveInstancesSeenBeforeAsync(now.AddHours(-1), TestContext.Current.CancellationToken));
        Assert.Empty((await store.ReadAsync(TestContext.Current.CancellationToken)).Registrations);

        await store.SaveInstanceAsync(new RegistryInstanceRecord
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = now,
            LastHeartbeatUtc = now,
        }, TestContext.Current.CancellationToken);

        Assert.Equal(registration, Assert.Single((await store.ReadAsync(TestContext.Current.CancellationToken)).Registrations));
        Assert.Single(await store.GetCapabilitiesAsync("orders", "2", ["build-1"], TestContext.Current.CancellationToken));
        var restored = await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("RegistryRegistrations")
            .Find(Builders<BsonDocument>.Filter.Empty).SingleAsync(TestContext.Current.CancellationToken);
        Assert.False(restored["inactive"].AsBoolean);
        Assert.False(restored.Contains("inactiveExpiresAtTicks"));
    }

    [Fact]
    public async Task InactiveBuildPayload_IsRemovedAfterConfiguredRetention()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(1));
        using var provider = fixture.BuildProvider(database, registry: true, time: time,
            registryOptions: new KaleidoRegistryOptions { Retention = TimeSpan.FromHours(1) });
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = time.GetUtcNow().AddHours(-2),
        };
        await store.AddRegistrationAsync(registration, Document("orders", "2"), TestContext.Current.CancellationToken);
        await store.SaveInstanceAsync(new RegistryInstanceRecord
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = registration.RegisteredUtc,
            LastHeartbeatUtc = registration.RegisteredUtc,
        }, TestContext.Current.CancellationToken);
        await store.RemoveInstancesSeenBeforeAsync(time.GetUtcNow().AddHours(-1), TestContext.Current.CancellationToken);
        var collection = new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("RegistryRegistrations");
        Assert.Equal(1, await collection.CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty((await store.ReadAsync(TestContext.Current.CancellationToken)).Registrations);

        time.Advance(TimeSpan.FromHours(1) - TimeSpan.FromTicks(1));
        await store.RemoveInstancesSeenBeforeAsync(time.GetUtcNow(), TestContext.Current.CancellationToken);
        Assert.Equal(1, await collection.CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, cancellationToken: TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromTicks(1));
        await store.RemoveInstancesSeenBeforeAsync(time.GetUtcNow(), TestContext.Current.CancellationToken);
        Assert.Equal(0, await collection.CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, cancellationToken: TestContext.Current.CancellationToken));
        var returning = new RegistryInstanceRecord
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "orders",
            ServiceVersion = "2",
            BuildVersion = "build-1",
            RegisteredUtc = time.GetUtcNow(),
            LastHeartbeatUtc = time.GetUtcNow(),
        };
        var expired = await Assert.ThrowsAsync<KaleidoFrameworkException>(() =>
            store.SaveInstanceAsync(returning, TestContext.Current.CancellationToken));
        Assert.Equal(MongoDbErrorCodes.RegistrationExpired, expired.Code);
        Assert.Empty((await store.ReadAsync(TestContext.Current.CancellationToken)).Instances);
        var lateHeartbeat = Guid.NewGuid();
        await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("RegistryInstances").InsertOneAsync(new BsonDocument
            {
                ["_id"] = lateHeartbeat.ToString("N"),
                ["serviceKey"] = "orders",
                ["serviceName"] = "orders",
                ["serviceVersion"] = "2",
                ["buildVersion"] = "build-1",
                ["healthy"] = true,
                ["registeredUtc"] = time.GetUtcNow().UtcTicks,
                ["lastHeartbeatUtc"] = time.GetUtcNow().UtcTicks,
            }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(RegistryInstanceChange.Unknown, await store.RenewInstanceAsync(lateHeartbeat,
            time.GetUtcNow(), healthy: true, null, TestContext.Current.CancellationToken));
        Assert.Empty((await store.ReadAsync(TestContext.Current.CancellationToken)).Instances);

        await store.AddRegistrationAsync(registration, Document("orders", "2"), TestContext.Current.CancellationToken);
        await store.SaveInstanceAsync(returning, TestContext.Current.CancellationToken);
        Assert.Equal(registration, Assert.Single((await store.ReadAsync(TestContext.Current.CancellationToken)).Registrations));
    }

    [Fact]
    public async Task ConcurrentHousekeeping_RetiresAnExpiredBuildOnce()
    {
        var database = $"registry_{Guid.NewGuid():N}";
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(1));
        using var provider = fixture.BuildProvider(database, registry: true, time: time,
            registryOptions: new KaleidoRegistryOptions { Retention = TimeSpan.FromHours(1) });
        using (var scope = provider.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
            var registration = new RegistryRegistrationRecord
            {
                ServiceName = "orders",
                ServiceVersion = "2",
                BuildVersion = "build-1",
                RegisteredUtc = time.GetUtcNow().AddHours(-2),
            };
            await store.AddRegistrationAsync(registration, Document("orders", "2"), TestContext.Current.CancellationToken);
            await store.SaveInstanceAsync(new RegistryInstanceRecord
            {
                InstanceId = Guid.NewGuid(),
                ServiceName = "orders",
                ServiceVersion = "2",
                BuildVersion = "build-1",
                RegisteredUtc = registration.RegisteredUtc,
                LastHeartbeatUtc = registration.RegisteredUtc,
            }, TestContext.Current.CancellationToken);
            await store.RemoveInstancesSeenBeforeAsync(time.GetUtcNow().AddHours(-1), TestContext.Current.CancellationToken);
        }

        time.Advance(TimeSpan.FromHours(1));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sweeps = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            using var scope = provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>()
                .RemoveInstancesSeenBeforeAsync(time.GetUtcNow(), TestContext.Current.CancellationToken);
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(sweeps);

        var mongo = new MongoClient(fixture.ConnectionString).GetDatabase(database);
        Assert.Equal(0, await mongo.GetCollection<BsonDocument>("RegistryRegistrations")
            .CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, await mongo.GetCollection<BsonDocument>("RegistryRetiredBuilds")
            .CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, cancellationToken: TestContext.Current.CancellationToken));
    }

    private static RegistryDocument Document(string service, string version) => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow, Revision = "current" },
        Diagnostics = new RegistryDiagnostics(),
        Services = [new ServiceDefinition
        {
            Id = new ServiceReference { Name = service, Version = version },
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        }],
    };

    protected override IKaleidoRegistryStore CreateStore()
    {
        var scope = _provider.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
    }

    public void Dispose()
    {
        foreach (var scope in _scopes)
        {
            scope.Dispose();
        }

        _provider.Dispose();
    }
}

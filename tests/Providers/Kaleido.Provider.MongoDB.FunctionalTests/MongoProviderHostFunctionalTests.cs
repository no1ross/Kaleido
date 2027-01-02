using System.Text.Json;
using Kaleido.Exceptions;
using Kaleido.Process.Exceptions;
using Kaleido.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB.FunctionalTests;

[Collection(MongoReplicaSetFixture.Collection)]
public sealed class MongoProviderHostFunctionalTests(MongoReplicaSetFixture fixture)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACommittedTransition_PersistsProcessStateAndItsEventAcrossScopes()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var context = NewContext("orders");
        using (var writer = provider.CreateScope())
        {
            await using var transaction = await writer.ServiceProvider.GetRequiredService<IProcessTransactions>().BeginAsync(Cancel);
            var saved = await writer.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(context, Cancel);
            Assert.Equal(1, saved.Version);
            await writer.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>().AddAsync([NewEvent(context)], Cancel);
            await transaction.CommitAsync(CancellationToken.None);
        }

        using var reader = provider.CreateScope();
        var loaded = await reader.ServiceProvider.GetRequiredService<IProcessContextStore>().LoadAsync(context.Key, Cancel);
        Assert.Equal(1, Assert.IsType<ProcessContext>(loaded).Version);
        var claimed = await reader.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
            .ClaimEventsAsync(10, TimeSpan.FromMinutes(1), Cancel);
        Assert.Equal(context.ProcessId, Assert.Single(claimed).EventId);
    }

    [Fact]
    public async Task SaveInsideATransition_CanBeReadInThatSameSessionBeforeCommit()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var context = NewContext("orders");
        using var scope = provider.CreateScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IProcessTransactions>().BeginAsync(Cancel);
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
        await store.SaveAsync(context, Cancel);

        var loaded = await store.LoadAsync(context.Key, Cancel);

        Assert.Equal(1, Assert.IsType<ProcessContext>(loaded).Version);
        await transaction.CommitAsync(CancellationToken.None);
    }

    [Fact]
    public async Task DuplicateCreationInsideATransition_ReportsProcessConflict()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var context = NewContext("orders");
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
        await store.SaveAsync(context, Cancel);
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IProcessTransactions>().BeginAsync(Cancel);

        await Assert.ThrowsAsync<ProcessConcurrencyException>(() => store.SaveAsync(context, Cancel));
    }

    [Fact]
    public async Task CreatingTheSameProcessTwice_IsAConflictWithoutReplacingTheStoredState()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
        var process = NewContext("orders");
        await store.SaveAsync(process, Cancel);

        await Assert.ThrowsAsync<ProcessConcurrencyException>(() => store.SaveAsync(process, Cancel));

        Assert.Equal(1, Assert.IsType<ProcessContext>(await store.LoadAsync(process.Key, Cancel)).Version);
    }

    [Fact]
    public async Task AnUncommittedTransition_LeavesNeitherStateNorAnEvent()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var context = NewContext("orders");
        using (var writer = provider.CreateScope())
        {
            await using (await writer.ServiceProvider.GetRequiredService<IProcessTransactions>().BeginAsync(Cancel))
            {
                await writer.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(context, Cancel);
                await writer.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>().AddAsync([NewEvent(context)], Cancel);
            }
        }

        using var reader = provider.CreateScope();
        Assert.Null(await reader.ServiceProvider.GetRequiredService<IProcessContextStore>().LoadAsync(context.Key, Cancel));
        Assert.Empty(await reader.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
            .ClaimEventsAsync(10, TimeSpan.FromMinutes(1), Cancel));
    }

    [Fact]
    public async Task OptimisticSave_RejectsAStaleVersionWithoutReplacingTheStoredState()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var context = NewContext("orders");
        using var writer = provider.CreateScope();
        var store = writer.ServiceProvider.GetRequiredService<IProcessContextStore>();
        var first = await store.SaveAsync(context, Cancel);
        ProcessContext next;
        await using (var transaction = await writer.ServiceProvider.GetRequiredService<IProcessTransactions>().BeginAsync(Cancel))
        {
            next = await store.SaveAsync(first with { State = ProcessExecutionState.Complete }, Cancel);
            await transaction.CommitAsync(CancellationToken.None);
        }

        await Assert.ThrowsAsync<ProcessConcurrencyException>(() => store.SaveAsync(first, Cancel));

        Assert.Equal(2, next.Version);
        using var reader = provider.CreateScope();
        Assert.Equal(ProcessExecutionState.Complete,
            Assert.IsType<ProcessContext>(await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
                .LoadAsync(context.Key, Cancel)).State);
    }

    [Fact]
    public async Task ProcessState_RoundTripsPendingQuestionsAndOrderedNextSteps()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var context = NewContext("orders") with
        {
            State = ProcessExecutionState.AwaitingInformation,
            RequiredStep = "AnswerStep",
            RequiredInformationRequest = new InformationRequest
            {
                InformationRequestId = "confirm-order",
                ExchangeId = "exchange-1",
                Items = [new InformationItem { Id = "answer", Text = "Confirm?", Type = InputItemType.Text }],
            },
            AvailableSteps = ["AnswerStep", "ReviewStep"],
            Steps = [new StepContext { StepName = "StartStep", Status = StepExecutionStatus.Completed, FirstExecuted = now }],
        };
        using (var writer = provider.CreateScope())
        {
            await writer.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(context, Cancel);
        }

        using var reader = provider.CreateScope();
        var loaded = Assert.IsType<ProcessContext>(await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
            .LoadAsync(context.Key, Cancel));
        Assert.Equal(["AnswerStep", "ReviewStep"], loaded.AvailableSteps);
        Assert.Equal("exchange-1", loaded.RequiredInformationRequest?.ExchangeId);
        Assert.Equal("Confirm?", Assert.Single(loaded.RequiredInformationRequest?.Items ?? []).Text);
        Assert.Equal(now, Assert.Single(loaded.Steps).FirstExecuted);
    }

    [Fact]
    public async Task HandoffState_RetainsTheActualTargetVersionAcrossHostRestarts()
    {
        var database = $"service_{Guid.NewGuid():N}";
        var context = NewContext("orders") with
        {
            State = ProcessExecutionState.HandOff,
            TargetProcessorName = "returns",
            TargetProcessorVersion = "2",
        };
        using (var before = fixture.BuildProvider(database))
        using (var writer = before.CreateScope())
        {
            await writer.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(context, Cancel);
        }

        using var after = fixture.BuildProvider(database);
        using var reader = after.CreateScope();
        var loaded = Assert.IsType<ProcessContext>(await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
            .LoadAsync(context.Key, Cancel));
        Assert.Equal(("returns", "2"), (loaded.TargetProcessorName, loaded.TargetProcessorVersion));
    }

    [Fact]
    public async Task PurgeEnded_UsesExactScopeInclusiveCutoffAndBoundedBatchesWithoutTouchingOtherStores()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
        var cutoff = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var complete = NewContext("orders") with { State = ProcessExecutionState.Complete, UpdatedUtc = cutoff };
        var failure = NewContext("orders") with { State = ProcessExecutionState.BusinessFailure, UpdatedUtc = cutoff.AddTicks(-1) };
        var retained = new[]
        {
            NewContext("orders") with { State = ProcessExecutionState.HandOff, UpdatedUtc = cutoff.AddDays(-1) },
            NewContext("orders") with { State = ProcessExecutionState.Active, UpdatedUtc = cutoff.AddDays(-1) },
            NewContext("orders") with { State = ProcessExecutionState.Complete, UpdatedUtc = cutoff.AddTicks(1) },
            NewContext("orders") with { ProcessorVersion = "2", State = ProcessExecutionState.Complete, UpdatedUtc = cutoff.AddDays(-1) },
            NewContext("returns") with { State = ProcessExecutionState.Complete, UpdatedUtc = cutoff.AddDays(-1) },
            NewContext("orders") with { ProcessorVersion = null, State = ProcessExecutionState.Complete, UpdatedUtc = cutoff.AddDays(-1) },
        };
        foreach (var context in new[] { complete, failure }.Concat(retained))
        {
            await store.SaveAsync(context, Cancel);
        }

        var mongo = new MongoClient(fixture.ConnectionString).GetDatabase(database);
        var contexts = mongo.GetCollection<BsonDocument>("ProcessContexts");
        var saved = await contexts.Find(new BsonDocument("_id.processId", complete.ProcessId.ToString("N")))
            .FirstAsync(Cancel);
        Assert.Equal((int)ProcessExecutionState.Complete, saved["state"].AsInt32);
        Assert.Equal(cutoff.UtcTicks, saved["updatedUtc"].AsInt64);
        using (var indexes = await contexts.Indexes.ListAsync(Cancel))
        {
            Assert.DoesNotContain(await indexes.ToListAsync(Cancel), x => x["name"].AsString == "process_ended_retention");
        }

        var legacy = NewContext("orders") with { State = ProcessExecutionState.Complete, UpdatedUtc = cutoff.AddDays(-1) };
        await contexts.InsertOneAsync(new BsonDocument
        {
            ["_id"] = new BsonDocument
            {
                ["processor"] = "orders",
                ["version"] = "1",
                ["processId"] = legacy.ProcessId.ToString("N"),
            },
            ["version"] = 1L,
            ["payload"] = JsonSerializer.Serialize(legacy with { Version = 1 }),
        }, cancellationToken: Cancel);
        var eventRecord = NewEvent(complete);
        await scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>().AddAsync([eventRecord], Cancel);
        var admission = Admission(DateTimeOffset.UtcNow);
        await scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>().AdmitAsync(admission, Cancel);

        Assert.Equal(1, await store.PurgeEndedAsync(new ProcessStoreScope("orders", "1"), cutoff, 1, Cancel));
        using (var indexes = await contexts.Indexes.ListAsync(Cancel))
        {
            Assert.Single(await indexes.ToListAsync(Cancel), x => x["name"].AsString == "process_ended_retention");
        }

        Assert.Equal(1, await store.PurgeEndedAsync(new ProcessStoreScope("orders", "1"), cutoff, 1, Cancel));
        Assert.Equal(0, await store.PurgeEndedAsync(new ProcessStoreScope("orders", "1"), cutoff, 1, Cancel));
        Assert.Null(await store.LoadAsync(complete.Key, Cancel));
        Assert.Null(await store.LoadAsync(failure.Key, Cancel));
        foreach (var context in retained.Append(legacy))
        {
            Assert.NotNull(await store.LoadAsync(context.Key, Cancel));
        }

        Assert.Equal(eventRecord.EventId, Assert.Single(await scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
            .ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel)).EventId);
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>()
            .AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, Cancel));
        Assert.Equal(1, await store.PurgeEndedAsync(new ProcessStoreScope("orders", null), cutoff, 1, Cancel));
        Assert.Null(await store.LoadAsync(retained[^1].Key, Cancel));
    }

    [Fact]
    public async Task ConcurrentPurgeEnded_CountsOnlySuccessfulDeletesAndLeavesResumedState()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
        var cutoff = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var resumed = await store.SaveAsync(NewContext("orders") with
        {
            State = ProcessExecutionState.Complete,
            UpdatedUtc = cutoff,
        }, Cancel);
        await store.SaveAsync(resumed with { State = ProcessExecutionState.Active, UpdatedUtc = cutoff.AddDays(1) }, Cancel);
        var ended = NewContext("orders") with { State = ProcessExecutionState.BusinessFailure, UpdatedUtc = cutoff };
        await store.SaveAsync(ended, Cancel);

        var sweeps = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            store.PurgeEndedAsync(new ProcessStoreScope("orders", "1"), cutoff, 10, Cancel)));

        Assert.Equal(1, sweeps.Sum());
        Assert.Null(await store.LoadAsync(ended.Key, Cancel));
        Assert.Equal(ProcessExecutionState.Active, Assert.IsType<ProcessContext>(await store.LoadAsync(resumed.Key, Cancel)).State);
    }

    [Fact]
    public async Task IdempotencyAdmission_IsFencedAndReplaysOpaqueBytes()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}", time: time);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();
        var first = Admission(time.GetUtcNow());

        Assert.Null(await store.AdmitAsync(first, Cancel));
        var replacement = first with { AdmissionId = Guid.NewGuid() };
        Assert.Equal(first.AdmissionId, Assert.IsType<IdempotencyRecord>(await store.AdmitAsync(replacement, Cancel)).AdmissionId);
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(first.AdmissionId, Assert.IsType<IdempotencyRecord>(await store.AdmitAsync(replacement, Cancel)).AdmissionId);
        Assert.False(await store.CompleteAsync(replacement with
        {
            State = IdempotencyState.Completed,
            Replay = new IdempotencyReplay("binary/v1", [0, 255]),
        }, Cancel));
        Assert.True(await store.CompleteAsync(first with
        {
            State = IdempotencyState.Completed,
            Replay = new IdempotencyReplay("binary/v1", [0, 255]),
        }, Cancel));

        var replay = Assert.IsType<IdempotencyRecord>(await store.AdmitAsync(replacement, Cancel)).Replay;
        Assert.Equal("binary/v1", Assert.IsType<IdempotencyReplay>(replay).Format);
        Assert.Equal([0, 255], replay.Payload);
    }

    [Fact]
    public async Task ASecondTransitionInOneScope_IsRefusedWithoutLosingTheFirstSession()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        using var scope = provider.CreateScope();
        var transitions = scope.ServiceProvider.GetRequiredService<IProcessTransactions>();
        var current = scope.ServiceProvider.GetRequiredService<IMongoKaleidoTransaction>();
        await using var first = await transitions.BeginAsync(Cancel);
        var held = Assert.IsAssignableFrom<IClientSessionHandle>(current.Current);

        var exception = await Assert.ThrowsAsync<KaleidoFrameworkException>(() => transitions.BeginAsync(Cancel));

        Assert.Equal(MongoDbErrorCodes.TransactionAlreadyActive, exception.Code);
        Assert.Same(held, current.Current);
    }

    [Fact]
    public async Task SharedDatabase_KeepsTheSameProcessIdSeparateByServiceAndVersion()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var orders = fixture.BuildProvider(database, "orders");
        using var returns = fixture.BuildProvider(database, "returns");
        var id = Guid.NewGuid();
        var first = NewContext("orders") with { ProcessId = id, ProcessorVersion = "1" };
        var second = NewContext("returns") with { ProcessId = id, ProcessorVersion = "2" };

        using (var orderScope = orders.CreateScope())
        using (var returnScope = returns.CreateScope())
        {
            await orderScope.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(first, Cancel);
            await returnScope.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(second, Cancel);
        }

        using var reader = orders.CreateScope();
        var store = reader.ServiceProvider.GetRequiredService<IProcessContextStore>();
        Assert.Equal("orders", Assert.IsType<ProcessContext>(await store.LoadAsync(first.Key, Cancel)).ProcessorName);
        Assert.Equal("returns", Assert.IsType<ProcessContext>(await store.LoadAsync(second.Key, Cancel)).ProcessorName);
        Assert.Null(await store.LoadAsync(new ProcessKey("orders", "2", id), Cancel));
    }

    [Fact]
    public async Task UnversionedLegacyState_RoundTripsWithoutBecomingTheCurrentServiceVersion()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        var legacy = NewContext("orders") with { ProcessorVersion = null };
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
        await store.SaveAsync(legacy, Cancel);

        Assert.Null(Assert.IsType<ProcessContext>(await store.LoadAsync(legacy.Key, Cancel)).ProcessorVersion);
        Assert.Null(await store.LoadAsync(new ProcessKey("orders", "1", legacy.ProcessId), Cancel));
    }

    [Fact]
    public async Task TwoRelayHosts_LeaseAnEventOnceAndFenceItsFormerOwner()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var database = $"service_{Guid.NewGuid():N}";
        using var orders = fixture.BuildProvider(database, "orders", time: time);
        using var returns = fixture.BuildProvider(database, "returns", time: time);
        using var orderScope = orders.CreateScope();
        using var returnScope = returns.CreateScope();
        var first = orderScope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();
        var second = returnScope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();
        var entry = NewEvent(NewContext("orders")) with { OccurredUtc = time.GetUtcNow() };
        await first.AddAsync([entry], Cancel);

        var claims = await Task.WhenAll(first.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel),
            second.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel));
        Assert.Single(claims.SelectMany(x => x));
        var previous = claims[0].Count == 1 ? first : second;
        var next = claims[0].Count == 1 ? second : first;
        await next.CompleteEventAsync(entry.EventId, Cancel);
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1));
        Assert.Equal(entry.EventId, Assert.Single(await next.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel)).EventId);
        await previous.FailEventAsync(entry.EventId, null, "expired owner", Cancel);
        await next.CompleteEventAsync(entry.EventId, Cancel);
        Assert.Empty(await first.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel));
    }

    [Fact]
    public async Task OutboxFailure_RetriesThenParksWhileHealthTracksTheRelay()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}", time: time);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();
        var entry = NewEvent(NewContext("orders")) with
        {
            OccurredUtc = time.GetUtcNow(),
            ServiceVersion = null,
            LastError = "prior attempt",
        };
        await store.RecordRelayAsync(new KaleidoOutboxRelay
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "relay",
            Publisher = "test",
            SeenUtc = time.GetUtcNow(),
        }, Cancel);
        await store.AddAsync([entry], Cancel);
        var initial = await store.GetStatusAsync(time.GetUtcNow(), 10, Cancel);
        Assert.Equal(1, initial.DueCount);
        Assert.Equal(time.GetUtcNow(), initial.LastRelaySeenUtc);
        Assert.Equal(time.GetUtcNow(), initial.OldestDueUtc);
        var maximum = await store.GetStatusAsync(time.GetUtcNow(), int.MaxValue, Cancel);
        Assert.Equal(1, maximum.DueCount);
        Assert.Equal(time.GetUtcNow(), maximum.OldestDueUtc);

        Assert.Single(await store.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel));
        await store.FailEventAsync(entry.EventId, time.GetUtcNow().AddMinutes(5), new string('x', 2100), Cancel);
        Assert.Equal(0, (await store.GetStatusAsync(time.GetUtcNow(), 10, Cancel)).DueCount);
        time.Advance(TimeSpan.FromMinutes(5));
        var retried = Assert.Single(await store.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel));
        Assert.Equal(1, retried.Attempts);
        Assert.Equal(2000, retried.LastError?.Length);
        await store.FailEventAsync(entry.EventId, null, "parked", Cancel);
        Assert.Equal(0, (await store.GetStatusAsync(time.GetUtcNow(), 10, Cancel)).DueCount);
        Assert.Empty(await store.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), Cancel));
    }

    [Fact]
    public async Task OutboxStatus_BoundsDueCountAndSkipsOldestWhenOverThreshold()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();
        var now = DateTimeOffset.UtcNow;
        var old = NewEvent(NewContext("orders")) with { OccurredUtc = now.AddHours(-2), NextAttemptUtc = now.AddMinutes(-1) };
        var recent = NewEvent(NewContext("orders")) with { OccurredUtc = now.AddMinutes(-1), NextAttemptUtc = now.AddMinutes(-1) };
        var future = NewEvent(NewContext("orders")) with { OccurredUtc = now.AddHours(-3), NextAttemptUtc = now.AddMinutes(1) };
        var parked = NewEvent(NewContext("orders")) with { OccurredUtc = now.AddHours(-4), IsParked = true };
        await store.AddAsync([old, recent, future, parked], Cancel);

        var over = await store.GetStatusAsync(now, 1, Cancel);
        var within = await store.GetStatusAsync(now, 2, Cancel);

        Assert.Equal(2, over.DueCount);
        Assert.Null(over.OldestDueUtc);
        Assert.Equal(2, within.DueCount);
        Assert.Equal(old.OccurredUtc, within.OldestDueUtc);
    }

    [Fact]
    public async Task FirstOutboxStatus_DoesNotCreateIndexesOrCollections()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();

        var status = await store.GetStatusAsync(DateTimeOffset.UtcNow, 10, Cancel);

        Assert.Equal(0, status.DueCount);
        Assert.Null(status.LastRelaySeenUtc);
        Assert.Null(status.OldestDueUtc);
        var mongo = new MongoClient(fixture.ConnectionString).GetDatabase(database);
        using var collections = await mongo.ListCollectionNamesAsync(cancellationToken: Cancel);
        Assert.Empty(await collections.ToListAsync(Cancel));
    }

    [Fact]
    public async Task OutboxProvider_CreatesIndexesForDueClaimsAndRelayHealth()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();
        await store.AddAsync([NewEvent(NewContext("orders"))], Cancel);
        await store.RecordRelayAsync(new KaleidoOutboxRelay
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "relay",
            Publisher = "test",
            SeenUtc = DateTimeOffset.UtcNow,
        }, Cancel);
        var mongo = new MongoClient(fixture.ConnectionString).GetDatabase(database);
        using var events = await mongo.GetCollection<BsonDocument>("OutboxEvents").Indexes.ListAsync(Cancel);
        Assert.Contains("outbox_claim_due", (await events.ToListAsync(Cancel)).Select(x => x["name"].AsString));
        using var relays = await mongo.GetCollection<BsonDocument>("OutboxRelays").Indexes.ListAsync(Cancel);
        Assert.Contains("outbox_relay_seen", (await relays.ToListAsync(Cancel)).Select(x => x["name"].AsString));
    }

    [Fact]
    public async Task ConcurrentFirstOutboxWrites_InitializeIndexesOnceAcrossScopes()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task.WaitAsync(Cancel);
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>().RecordRelayAsync(new KaleidoOutboxRelay
            {
                InstanceId = Guid.NewGuid(),
                ServiceName = "relay",
                Publisher = "test",
                SeenUtc = DateTimeOffset.UtcNow,
            }, Cancel);
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(writes);

        var collection = new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("OutboxEvents");
        using var indexes = await collection.Indexes.ListAsync(Cancel);
        Assert.Single(await indexes.ToListAsync(Cancel), x => x["name"].AsString == "outbox_claim_due");
    }

    [Fact]
    public async Task IdempotencyAdmission_WithMaximumSupportedExpiration_RetainsTheKey()
    {
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}");
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();
        var admission = Admission(DateTimeOffset.UtcNow) with { ExpiresUtc = DateTimeOffset.MaxValue };

        Assert.Null(await store.AdmitAsync(admission, Cancel));
        Assert.Equal(admission.AdmissionId,
            Assert.IsType<IdempotencyRecord>(await store.AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, Cancel)).AdmissionId);
    }

    [Fact]
    public async Task IdempotencyExpiryIndex_IsCreatedOnceForTheSharedDatabase()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        for (var i = 0; i < 2; i++)
        {
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>()
                .AdmitAsync(Admission(DateTimeOffset.UtcNow) with { Key = $"orders:request-{i}" }, Cancel);
        }

        var indexes = await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("ProcessIdempotency").Indexes.ListAsync(Cancel);
        Assert.Single(await indexes.ToListAsync(Cancel), x => x["name"].AsString == "idempotency_expiry");
    }

    [Fact]
    public async Task ConcurrentAdmissions_CreateOneExpiryIndexWithoutSerializingEveryRequest()
    {
        var database = $"service_{Guid.NewGuid():N}";
        using var provider = fixture.BuildProvider(database);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = Enumerable.Range(0, 8).Select(async index =>
        {
            await start.Task.WaitAsync(Cancel);
            using var scope = provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>()
                .AdmitAsync(Admission(DateTimeOffset.UtcNow) with { Key = $"orders:concurrent:{index}" }, Cancel);
        }).ToArray();
        start.SetResult();

        foreach (var admitted in await Task.WhenAll(calls))
        {
            Assert.Null(admitted);
        }

        var indexes = await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("ProcessIdempotency").Indexes.ListAsync(Cancel);
        Assert.Single(await indexes.ToListAsync(Cancel), x => x["name"].AsString == "idempotency_expiry");
    }

    [Fact]
    public async Task ExpiredIdempotencyAdmission_CanBeReplacedButNotFinalizedByItsOldOwner()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}", time: time);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();
        var first = Admission(time.GetUtcNow());
        Assert.Null(await store.AdmitAsync(first, Cancel));
        time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromTicks(1));
        var newer = Admission(time.GetUtcNow());
        Assert.Null(await store.AdmitAsync(newer, Cancel));
        Assert.False(await store.ReleaseAsync(first.Key, first.AdmissionId, Cancel));
        Assert.True(await store.ReleaseAsync(newer.Key, newer.AdmissionId, Cancel));
    }

    [Fact]
    public async Task UnknownIdempotencyOutcome_IsRetainedWithoutReplayUntilItsExpiry()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}", time: time);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();
        var admission = Admission(time.GetUtcNow());
        Assert.Null(await store.AdmitAsync(admission, Cancel));

        Assert.True(await store.CompleteAsync(admission with { State = IdempotencyState.OutcomeUnknown }, Cancel));
        var seen = Assert.IsType<IdempotencyRecord>(await store.AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, Cancel));
        Assert.Equal(IdempotencyState.OutcomeUnknown, seen.State);
        Assert.Null(seen.Replay);
        Assert.False(await store.ReleaseAsync(admission.Key, admission.AdmissionId, Cancel));
    }

    [Fact]
    public async Task AnEmptyOutbox_HasNoRelayOrDueEvents()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var provider = fixture.BuildProvider($"service_{Guid.NewGuid():N}", time: time);
        using var scope = provider.CreateScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();

        var status = await outbox.GetStatusAsync(time.GetUtcNow(), 10, Cancel);

        Assert.Equal(0, status.DueCount);
        Assert.Null(status.LastRelaySeenUtc);
        Assert.Null(status.OldestDueUtc);
        Assert.Empty(await outbox.ClaimEventsAsync(2, TimeSpan.FromMinutes(1), Cancel));
    }

    [Fact]
    public async Task CompletedAdmission_WithoutOpaqueReplayBytes_IsRejectedOnRead()
    {
        var database = $"service_{Guid.NewGuid():N}";
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var admission = Admission(time.GetUtcNow());
        await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("ProcessIdempotency")
            .InsertOneAsync(new BsonDocument
            {
                ["_id"] = admission.Key,
                ["ProcessorName"] = admission.ProcessorName,
                ["ProcessorVersion"] = admission.ProcessorVersion,
                ["AdmissionId"] = admission.AdmissionId.ToString("D"),
                ["RequestHash"] = admission.RequestHash,
                ["State"] = (int)IdempotencyState.Completed,
                ["LeaseUntilUtc"] = admission.LeaseUntilUtc.UtcTicks,
                ["ExpiresUtc"] = admission.ExpiresUtc.UtcTicks,
                ["ExpiresAt"] = admission.ExpiresUtc.UtcDateTime,
                ["ReplayFormat"] = BsonNull.Value,
                ["ReplayPayload"] = BsonNull.Value,
            }, cancellationToken: Cancel);

        using var provider = fixture.BuildProvider(database, time: time);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();
        var exception = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            store.AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, Cancel));

        Assert.Equal(MongoDbErrorCodes.InvalidStoredRecord, exception.Code);
    }

    [Theory]
    [InlineData("bad-json")]
    [InlineData("wrong-owner")]
    [InlineData("missing-version")]
    [InlineData("null-json")]
    public async Task MalformedProcessState_FailsClosedInsteadOfReturningAnotherOwnersProcess(string corruption)
    {
        var database = $"service_{Guid.NewGuid():N}";
        var context = NewContext("orders");
        var record = new BsonDocument
        {
            ["_id"] = new BsonDocument
            {
                ["processor"] = "orders",
                ["version"] = "1",
                ["processId"] = context.ProcessId.ToString("N"),
            },
            ["version"] = 1L,
            ["payload"] = corruption switch
            {
                "bad-json" => "{",
                "null-json" => "null",
                _ => JsonSerializer.Serialize(context with
                {
                    ProcessorName = corruption == "wrong-owner" ? "returns" : "orders",
                    Version = 1,
                }),
            },
        };
        if (corruption == "missing-version")
        {
            record.Remove("version");
        }

        await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("ProcessContexts").InsertOneAsync(record, cancellationToken: Cancel);
        using var provider = fixture.BuildProvider(database);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();

        var exception = await Assert.ThrowsAsync<KaleidoConfigurationException>(() => store.LoadAsync(context.Key, Cancel));
        Assert.Equal(MongoDbErrorCodes.InvalidStoredRecord, exception.Code);
    }

    [Theory]
    [InlineData("bad-admission")]
    [InlineData("wrong-name")]
    [InlineData("state-text")]
    [InlineData("unknown-state")]
    [InlineData("missing-lease")]
    [InlineData("missing-expiry")]
    [InlineData("missing-date")]
    [InlineData("unexpected-replay")]
    [InlineData("bad-replay-payload")]
    public async Task MalformedIdempotencyRecord_IsNeverTreatedAsAnAdmittedRequest(string corruption)
    {
        var database = $"service_{Guid.NewGuid():N}";
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var admission = Admission(time.GetUtcNow());
        var record = new BsonDocument
        {
            ["_id"] = admission.Key,
            ["ProcessorName"] = admission.ProcessorName,
            ["ProcessorVersion"] = admission.ProcessorVersion,
            ["AdmissionId"] = admission.AdmissionId.ToString("D"),
            ["RequestHash"] = admission.RequestHash,
            ["State"] = (int)IdempotencyState.InProgress,
            ["LeaseUntilUtc"] = admission.LeaseUntilUtc.UtcTicks,
            ["ExpiresUtc"] = admission.ExpiresUtc.UtcTicks,
            ["ExpiresAt"] = admission.ExpiresUtc.UtcDateTime,
            ["ReplayFormat"] = BsonNull.Value,
            ["ReplayPayload"] = BsonNull.Value,
        };
        switch (corruption)
        {
            case "bad-admission": record["AdmissionId"] = "not-a-guid"; break;
            case "wrong-name": record["ProcessorName"] = 5; break;
            case "state-text": record["State"] = "completed"; break;
            case "unknown-state": record["State"] = 500; break;
            case "missing-lease": record.Remove("LeaseUntilUtc"); break;
            case "missing-expiry": record.Remove("ExpiresUtc"); break;
            case "missing-date": record.Remove("ExpiresAt"); break;
            case "unexpected-replay": record["ReplayFormat"] = "binary/v1"; break;
            case "bad-replay-payload":
                record["State"] = (int)IdempotencyState.Completed;
                record["ReplayFormat"] = "binary/v1";
                record["ReplayPayload"] = "not binary";
                break;
        }

        await new MongoClient(fixture.ConnectionString).GetDatabase(database)
            .GetCollection<BsonDocument>("ProcessIdempotency").InsertOneAsync(record, cancellationToken: Cancel);
        using var provider = fixture.BuildProvider(database, time: time);
        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();

        var exception = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            store.AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, Cancel));
        Assert.Equal(MongoDbErrorCodes.InvalidStoredRecord, exception.Code);
    }

    private static ProcessContext NewContext(string serviceName) => new()
    {
        ProcessId = Guid.NewGuid(),
        ProcessorName = serviceName,
        ProcessorVersion = "1",
        State = ProcessExecutionState.Active,
    };

    private static KaleidoOutboxEvent NewEvent(ProcessContext context) => new()
    {
        EventId = context.ProcessId,
        EventType = "test.mongo.transition",
        Payload = "{}",
        ServiceName = context.ProcessorName,
        ServiceVersion = context.ProcessorVersion,
        OccurredUtc = DateTimeOffset.UtcNow,
    };

    private static IdempotencyRecord Admission(DateTimeOffset now) => new()
    {
        Key = "orders:caller:request-1",
        ProcessorName = "orders",
        ProcessorVersion = "1",
        AdmissionId = Guid.NewGuid(),
        RequestHash = "request-hash",
        State = IdempotencyState.InProgress,
        LeaseUntilUtc = now.AddMinutes(1),
        ExpiresUtc = now.AddHours(1),
    };
}

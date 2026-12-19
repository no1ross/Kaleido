# Persistence

Kaleido stores three concerns behind contracts owned by Process (`Kaleido.Process.Storage`), Eventing (`Kaleido.Storage`) and Process.Server (`Kaleido.Process.Server.Idempotency`) ([ADR 0044](../decisions/0044-process-server-idempotency-ownership.md)). The current HTTP/SQLite adapters implement these contracts and use opaque replay bytes; **old SQLite replay rows are not converted** (#587). The compiled consumer-authored example below implements the current contracts on its own schema and is exercised by functional tests; it is not a replacement for the SQLite reference provider. Historical design: [ADR 0020](../decisions/0020-three-store-contracts.md), [ADR 0023](../decisions/0023-outbox-integration.md).

| Contract | Holds | Needed when |
|---|---|---|
| `IProcessContextStore` | the state of each process (one row per process, saved conditionally on its version) | the service has steps |
| `IKaleidoOutboxStore` | every event the service writes, until the relay publishes it ([Events and the outbox](events-and-outbox.md)) | always: every service writes its events |
| `IProcessIdempotencyStore` | the answers to requests sent with an `Idempotency-Key`, for replays | callers retry (the Kaleido clients always send a key) |

Optional: `IProcessTransactions`, one transaction around a state change and its event; state and outbox must join the **same provider session/transaction** for atomicity (not merely use the same database).

## The defaults are in memory

This heading is retained for existing links, but the former in-memory defaults are now an **explicit** provider choice:

`AddProcess()` does not register in-memory state or idempotency stores. [`Kaleido.Provider.InMemory`](../../src/Providers/Kaleido.Provider.InMemory/README.md)'s explicit `AddInMemoryProviders()` selects available in-memory Process/Process.Server/Eventing implementations for development; those stores lose state, events and replay records on restart and do not share records across instances. Choose durable implementations before production. A second, different provider for one store is a configuration conflict in either registration order (ADR 0049).

## Choose a storage provider

| Choice | Registration | For |
|---|---|---|
| SQLite reference provider | `AddSqliteProviders("orders")` or individual `AddSqliteContextProvider`, `AddSqliteOutboxProvider`, `AddSqliteIdempotencyProvider` (one service database); `AddSqliteRegistryProvider` for the authority's separate database | samples, local development, a reference to copy ([README](../../src/Providers/Kaleido.Provider.SQLite/README.md)) |
| Your own stores | `AddContextStore<T>()`, `AddOutboxStore<T>()`, `AddIdempotencyStore<T>()`, `AddTransactions<T>()` | production, on your database |
| MongoDB durable provider | `AddMongoProviders("orders", "orders_data")` for the service stores; `AddMongoRegistryProvider(uri, "registry_data")` for a separate authority database | production replica-set deployments ([README](../../src/Providers/Kaleido.Provider.MongoDB/README.md)) |
| In memory ([explicit Provider.InMemory](../../src/Providers/Kaleido.Provider.InMemory/README.md)) | `AddInMemoryProviders()` or an individual `AddInMemory*Provider()` | tests, local evaluation |

The SQLite provider does not create its schema: the host does, once at startup
(`EnsureCreatedAsync`, shown in the provider README), and it never migrates an existing database. Service-store files use WAL and a 10-second default SQLite busy/EF command timeout (configurable with a positive `Default Timeout` in the connection string) so local writers can wait briefly without replaying a handler. SQLite still has one writer and is not supported on a network share; use a server database for multiple machines. A named `Mode=Memory;Cache=Shared` connection string keeps the schema across scopes until the host is disposed; plain `:memory:` is private to each connection. The [SQLite README](../../src/Providers/Kaleido.Provider.SQLite/README.md#concurrent-service-stores-and-named-in-memory-databases) explains this and the separate authoritative Registry database.

MongoDB is the supported server-database choice for hosts on several machines. Service state, outbox and idempotency use one named database and a MongoDB **replica set** (required for state/outbox transactions); the authority's registration store is explicitly registered on its own database. Configure connection URIs from a secret provider and the host's TLS settings; no package selects a store or central Registry participation implicitly. An optional [`Kaleido.Provider.Redis`](../../src/Providers/Kaleido.Provider.Redis/README.md) tier registers `IDistributedCache` through `AddRedisCache("redis")` **after** the central authority is configured. It caches derived Registry views only, never registrations or Process state; the host still explicitly chooses a durable Registry authority store. Omit the Redis call for local HybridCache and full store-backed reads.

## Atomicity: one database, one transaction

More precisely: one **provider session**, not merely one database.

When a step completes, Kaleido saves the process state and writes the transition's event
(`ProcessCreated`, `StepCompleted`) in **one sequence**: begin, save the state, add the event,
commit, then wake the relay if this host runs it. A failure before the commit keeps **neither**.

```mermaid
sequenceDiagram
    autonumber
    participant K as Kaleido (one state transition)
    participant T as IProcessTransactions
    participant S as IProcessContextStore
    participant O as IKaleidoOutboxStore
    participant D as Your database

    rect rgba(70, 130, 180, 0.25)
        Note over K,D: One shared provider session/transaction
        K->>T: BeginAsync
        K->>S: SaveAsync(state)
        S->>D: write the state (conditional on its version)
        K->>O: AddAsync(the transition's event)
        O->>D: write the event
        K->>T: CommitAsync
    end
    Note over K: committed: wake this host's relay (if it runs one)
```

This holds **only when the context store and outbox participate in the same provider session/transaction**: one EF Core `DbContext`, a MongoDB session, or another provider transaction joined by both stores. The same database without a shared session does not make them atomic; across independent databases Kaleido does not attempt a distributed transaction.
Events that are not part of a state transition (a plan built, a query executed, a failure) are
written without a transaction, and a failure to write them never fails the request.

## Your own stores on EF Core

The following consumer-owned EF Core example and its compiled source implement the current Process and Eventing store contracts on a host-owned schema; Process.Server idempotency is a separate explicit store choice. The SQLite provider above is the ready-to-use reference choice; this recipe instead shows conditional saves, shared scoped `DbContext`/transactions and leased outbox delivery for a custom provider. Its compiled snippets and functional tests exercise the current contracts; a consumer still owns its schema and migrations. Its Process row also stores indexed state and UTC update ticks for the required bounded `PurgeEndedAsync`; existing consumer databases need an explicit schema migration before using this version of the recipe. The host never installs cleanup without `AddProcessPurge()` ([ADR 0069](../decisions/0069-opt-in-process-state-retention.md)).

<!-- snippet: persistence-dbcontext -->
```csharp
// One DbContext for the process state and the outbox: registered scoped, one per request, so the
// context store, the outbox store and the transaction share it.
public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<ProcessRow> Processes => Set<ProcessRow>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<OutboxRelayRow> OutboxRelays => Set<OutboxRelayRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // A process is stored under its processor, version and id: services and versions may share it.
        modelBuilder.Entity<ProcessRow>().HasKey(x => new { x.ProcessorName, x.ProcessorVersion, x.ProcessId });
        modelBuilder.Entity<ProcessRow>().HasIndex(x => new { x.ProcessorName, x.ProcessorVersion, x.StateKind, x.UpdatedUtcTicks });
        modelBuilder.Entity<OutboxMessage>().HasKey(x => x.EventId);
        modelBuilder.Entity<OutboxRelayRow>().HasKey(x => x.InstanceId);
    }
}

public sealed class ProcessRow
{
    public string ProcessorName { get; set; } = string.Empty;

    // Empty when the processor is unversioned: a key column is never null.
    public string ProcessorVersion { get; set; } = string.Empty;

    public Guid ProcessId { get; set; }

    public long Version { get; set; }

    public ProcessExecutionState StateKind { get; set; }

    public long UpdatedUtcTicks { get; set; }

    public string State { get; set; } = string.Empty;
}

// Times as UTC ticks, so due and expired entries are found with plain comparisons.
public sealed class OutboxMessage
{
    public Guid EventId { get; set; }

    public string EventType { get; set; } = string.Empty;

    public string ServiceName { get; set; } = string.Empty;

    public string? ServiceVersion { get; set; }

    public string Payload { get; set; } = string.Empty;

    public long OccurredUtc { get; set; }

    public int Attempts { get; set; }

    public long NextAttemptUtc { get; set; }

    public string? LastError { get; set; }

    public bool IsParked { get; set; }

    public string? LeaseOwner { get; set; }

    public long LeaseUntil { get; set; }
}

// A relay instance's heartbeat: the writers' health check reads it to know a relay drains the outbox.
public sealed class OutboxRelayRow
{
    public Guid InstanceId { get; set; }

    public string ServiceName { get; set; } = string.Empty;

    public string Publisher { get; set; } = string.Empty;

    public long SeenUtc { get; set; }
}
```

The Process context store saves **conditionally on its version**: a stale save throws `ProcessConcurrencyException` (`Kaleido.Process.Exceptions`, `pro_process_conflict`). Never overwrite.

<!-- snippet: persistence-context-store -->
```csharp
// Process state only, saved conditionally: a stale version is a conflict (409), never an overwrite.
// Every query matches the whole key - processor, version and id - so another service's or version's
// process under the same id (a hand-off) is never read or overwritten.
public sealed class OrdersContextStore(OrdersDbContext db) : IProcessContextStore
{
    public async Task<ProcessContext?> LoadAsync(ProcessKey key, CancellationToken cancellationToken) =>
        await ByKey(db.Processes.AsNoTracking(), key).SingleOrDefaultAsync(cancellationToken) is { } row
            ? JsonSerializer.Deserialize<ProcessContext>(row.State)
            : null;

    public async Task<ProcessContext> SaveAsync(ProcessContext context, CancellationToken cancellationToken)
    {
        var saved = context with { Version = context.Version + 1 };
        var state = JsonSerializer.Serialize(saved);

        if (context.Version == 0)
        {
            if (await ByKey(db.Processes, context.Key).AnyAsync(cancellationToken))
            {
                throw new ProcessConcurrencyException(context.ProcessId);
            }

            db.Processes.Add(new ProcessRow
            {
                ProcessorName = context.ProcessorName,
                ProcessorVersion = context.ProcessorVersion ?? string.Empty,
                ProcessId = context.ProcessId,
                Version = saved.Version,
                StateKind = saved.State,
                UpdatedUtcTicks = saved.UpdatedUtc.UtcTicks,
                State = state,
            });
            await db.SaveChangesAsync(cancellationToken);
            return saved;
        }

        var updated = await ByKey(db.Processes, context.Key)
            .Where(x => x.Version == context.Version)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.Version, saved.Version)
                .SetProperty(p => p.StateKind, saved.State)
                .SetProperty(p => p.UpdatedUtcTicks, saved.UpdatedUtc.UtcTicks)
                .SetProperty(p => p.State, state), cancellationToken);

        return updated == 1 ? saved : throw new ProcessConcurrencyException(context.ProcessId);
    }

    public async Task<int> PurgeEndedAsync(ProcessStoreScope scope, DateTimeOffset olderThanUtc, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.ProcessorName, nameof(scope));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxCount, 1000);
        cancellationToken.ThrowIfCancellationRequested();
        var version = scope.ProcessorVersion ?? string.Empty;
        var eligible = db.Processes.AsNoTracking().Where(row => row.ProcessorName == scope.ProcessorName
            && row.ProcessorVersion == version
            && (row.StateKind == ProcessExecutionState.Complete || row.StateKind == ProcessExecutionState.BusinessFailure)
            && row.UpdatedUtcTicks <= olderThanUtc.UtcTicks);
        var ids = await eligible.OrderBy(row => row.UpdatedUtcTicks).ThenBy(row => row.ProcessId)
            .Select(row => row.ProcessId).Take(maxCount).ToArrayAsync(cancellationToken);
        return ids.Length == 0 ? 0 : await eligible.Where(row => ids.Contains(row.ProcessId)).ExecuteDeleteAsync(cancellationToken);
    }

    private static IQueryable<ProcessRow> ByKey(IQueryable<ProcessRow> rows, ProcessKey key)
    {
        var version = key.ProcessorVersion ?? string.Empty;

        return rows.Where(x => x.ProcessorName == key.ProcessorName && x.ProcessorVersion == version && x.ProcessId == key.ProcessId);
    }
}
```

<!-- snippet: persistence-outbox -->
```csharp
// The outbox on the same DbContext: every event the service writes - a state transition's inside its
// transaction - and the relay's claims, each leased to one relay instance at a time.
public sealed record OutboxOwner(Guid InstanceId);

public sealed class OrdersOutboxStore(OrdersDbContext db, OutboxOwner owner, TimeProvider time) : IKaleidoOutboxStore
{
    private string Owner => owner.InstanceId.ToString("N");

    public async Task AddAsync(IReadOnlyCollection<KaleidoOutboxEvent> events, CancellationToken cancellationToken)
    {
        db.OutboxMessages.AddRange(events.Select(x => new OutboxMessage
        {
            EventId = x.EventId,
            EventType = x.EventType,
            ServiceName = x.ServiceName,
            ServiceVersion = x.ServiceVersion,
            Payload = x.Payload,
            OccurredUtc = x.OccurredUtc.UtcTicks,
            NextAttemptUtc = x.NextAttemptUtc.UtcTicks,
        }));

        await db.SaveChangesAsync(cancellationToken);
    }

    // A compare-and-set: the UPDATE re-checks that each entry is still unleased, so two relays claiming
    // at once never get the same one; each reads back only what it leased.
    public async Task<IReadOnlyList<KaleidoOutboxEvent>> ClaimEventsAsync(int maxCount, TimeSpan lease, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcTicks;
        var until = now + lease.Ticks;
        var due = await db.OutboxMessages.AsNoTracking()
            .Where(x => !x.IsParked && x.NextAttemptUtc <= now && x.LeaseUntil <= now)
            .OrderBy(x => x.OccurredUtc).Select(x => x.EventId).Take(maxCount)
            .ToListAsync(cancellationToken);

        await db.OutboxMessages
            .Where(x => due.Contains(x.EventId) && !x.IsParked && x.LeaseUntil <= now)
            .ExecuteUpdateAsync(x => x.SetProperty(m => m.LeaseOwner, Owner).SetProperty(m => m.LeaseUntil, until), cancellationToken);

        var claimed = await db.OutboxMessages.AsNoTracking()
            .Where(x => due.Contains(x.EventId) && x.LeaseOwner == Owner && x.LeaseUntil == until)
            .OrderBy(x => x.OccurredUtc)
            .ToListAsync(cancellationToken);

        return [.. claimed.Select(x => new KaleidoOutboxEvent
        {
            EventId = x.EventId,
            EventType = x.EventType,
            ServiceName = x.ServiceName,
            ServiceVersion = x.ServiceVersion,
            Payload = x.Payload,
            OccurredUtc = new DateTimeOffset(x.OccurredUtc, TimeSpan.Zero),
            Attempts = x.Attempts,
            NextAttemptUtc = new DateTimeOffset(x.NextAttemptUtc, TimeSpan.Zero),
            LastError = x.LastError,
        })];
    }

    // Both only while this instance still holds the lease.
    public Task CompleteEventAsync(Guid eventId, CancellationToken cancellationToken) =>
        Leased(eventId).ExecuteDeleteAsync(cancellationToken);

    public Task FailEventAsync(Guid eventId, DateTimeOffset? retryAtUtc, string errorMessage, CancellationToken cancellationToken) =>
        Leased(eventId).ExecuteUpdateAsync(
            x => x.SetProperty(m => m.Attempts, m => m.Attempts + 1)
                .SetProperty(m => m.LastError, errorMessage)
                .SetProperty(m => m.NextAttemptUtc, (retryAtUtc ?? time.GetUtcNow()).UtcTicks)
                .SetProperty(m => m.IsParked, retryAtUtc == null)
                .SetProperty(m => m.LeaseOwner, (string?)null)
                .SetProperty(m => m.LeaseUntil, 0L),
            cancellationToken);

    // The relay's heartbeat, one row per relay instance.
    public async Task RecordRelayAsync(KaleidoOutboxRelay relay, CancellationToken cancellationToken)
    {
        var row = await db.OutboxRelays.FindAsync([relay.InstanceId], cancellationToken);

        if (row is null)
        {
            db.OutboxRelays.Add(row = new OutboxRelayRow { InstanceId = relay.InstanceId });
        }

        (row.ServiceName, row.Publisher, row.SeenUtc) = (relay.ServiceName, relay.Publisher, relay.SeenUtc.UtcTicks);
        await db.SaveChangesAsync(cancellationToken);
    }

    // What the outbox health check reads: the last heartbeat and the due entries.
    public async Task<KaleidoOutboxStatus> GetStatusAsync(DateTimeOffset now, int backlogMaxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(backlogMaxCount);
        var due = db.OutboxMessages.AsNoTracking().Where(x => !x.IsParked && x.NextAttemptUtc <= now.UtcTicks);
        var seen = await db.OutboxRelays.AsNoTracking().MaxAsync(x => (long?)x.SeenUtc, cancellationToken);
        var occurred = await due.Select(x => x.OccurredUtc)
            .Take(backlogMaxCount == int.MaxValue ? int.MaxValue : backlogMaxCount + 1)
            .ToListAsync(cancellationToken);
        long count = occurred.Count;
        if (backlogMaxCount == int.MaxValue && count == int.MaxValue && await due.Skip(int.MaxValue).Take(1).AnyAsync(cancellationToken))
        {
            count++;
        }

        return new KaleidoOutboxStatus
        {
            LastRelaySeenUtc = seen is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null,
            DueCount = count,
            OldestDueUtc = count > backlogMaxCount || count == 0 ? null : new DateTimeOffset(occurred.Min(), TimeSpan.Zero),
        };
    }

    private IQueryable<OutboxMessage> Leased(Guid eventId)
    {
        var now = time.GetUtcNow().UtcTicks;

        return db.OutboxMessages.Where(x => x.EventId == eventId && x.LeaseOwner == Owner && x.LeaseUntil > now);
    }
}
```

<!-- snippet: persistence-transactions -->
```csharp
// One database transaction per state transition, on the shared DbContext: the state and its event
// commit together, or neither is kept.
public sealed class OrdersTransactions(OrdersDbContext db) : IProcessTransactions
{
    public async Task<IProcessTransaction> BeginAsync(CancellationToken cancellationToken) =>
        new Transaction(await db.Database.BeginTransactionAsync(cancellationToken));

    private sealed class Transaction(IDbContextTransaction transaction) : IProcessTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();   // without a commit: rolled back
    }
}
```

<!-- snippet: persistence-registration -->
```csharp
services.AddDbContext<OrdersDbContext>(o => o.UseSqlite(connectionString));   // scoped
services.AddSingleton(new OutboxOwner(Guid.NewGuid()));

return services.AddKaleido(configuration, new() { ServiceName = "orders", ServiceVersion = "1", Assemblies = [typeof(OrdersContextStore).Assembly] })
    .AddEventing()
    .AddProcess()
    .AddContextStore<OrdersContextStore>()
    .AddOutboxStore<OrdersOutboxStore>()
    .AddTransactions<OrdersTransactions>()
    // This example keeps its idempotency records in memory; a production host registers a
    // durable IProcessIdempotencyStore (AddIdempotencyStore<T>(), AddSqliteIdempotencyProvider).
    .AddInMemoryIdempotencyProvider();
```

Choose stores explicitly: Process state via `AddContextStore<T>()`, Eventing outbox via `AddOutboxStore<T>()`, and neutral server admission via Process.Server's `AddIdempotencyStore<T>()` when that capability is used. [`Kaleido.Provider.InMemory`](../../src/Providers/Kaleido.Provider.InMemory/README.md) offers `AddInMemoryProviders()` for local development or `AddInMemoryIdempotencyProvider()` for just the admission store; deployed services choose durable stores. Hosting still reports `stores_not_chosen` when a required store has no provider ([ADR 0049](../decisions/0049-one-provider-per-store.md), [ADR 0044](../decisions/0044-process-server-idempotency-ownership.md)).

The outbox store above also serves the relay (`AddOutboxRelay<TPublisher>()`, on this service or on
another host reading the same database): its claims are leased compare-and-sets, so several relay
instances never publish one entry twice. The SQLite provider's store is the reference.

**Several services on one database.** Every record is scoped by the service and its version: the
context store's key is `ProcessKey` (processor, version, process id), and every query must match all
three, so services and versions may share the database. A document store (MongoDB) keys a process by
the three, for example a compound `_id`.

## Which store for which concern

- **One store per contract** per service: two implementations fail at startup
  (`conflicting_store`), as do two outbox stores or two relays with different publishers
  (`conflicting_outbox`).
- **Idempotency records** can live elsewhere (a cache with expiry is fine): they are not part of the
  transaction.
- **Several instances** share the stores: the conditional save is what makes concurrent calls for
  one process safe ([Deployment](deployment.md)).

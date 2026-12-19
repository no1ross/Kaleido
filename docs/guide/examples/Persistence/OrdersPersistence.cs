using System.Text.Json;
using Kaleido.Eventing;
using Kaleido.Process;
using Kaleido.Process.Context;
using Kaleido.Process.Exceptions;
using Kaleido.Process.Storage;
using Kaleido.Provider.InMemory;
using Kaleido.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Guide.Examples.Persistence;

// snippet: persistence-dbcontext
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
// end snippet

// snippet: persistence-context-store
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
// end snippet

// snippet: persistence-outbox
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
// end snippet

// snippet: persistence-transactions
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
// end snippet

public static class OrdersPersistence
{
    public static IKaleidoBuilder AddOrdersPersistence(IServiceCollection services, IConfiguration configuration, string connectionString)
    {
        // snippet: persistence-registration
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
        // end snippet
    }
}

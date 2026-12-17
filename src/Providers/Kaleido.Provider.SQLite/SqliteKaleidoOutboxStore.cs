using Kaleido.Provider.SQLite.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kaleido.Provider.SQLite;

// The storage of Kaleido's built-in outbox, in the OutboxEvents table: entries are added inside the
// transition's transaction when SqliteProcessTransactions opened one on this DbContext (state and
// events commit together), on their own otherwise, and leased to the relay of this instance.
internal sealed class SqliteKaleidoOutboxStore(
    SqliteKaleidoContextDbContext dbContext,
    KaleidoServiceOptions serviceOptions,
    TimeProvider time)
    : IKaleidoOutboxStore
{
    internal const int MaxErrorLength = 2000;

    public async Task AddAsync(IReadOnlyCollection<KaleidoOutboxEvent> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);

        dbContext.OutboxEvents.AddRange(events.Select(x => x.ToEntity()));
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    // Each statement is atomic in SQLite (writers are serialized): the UPDATE re-checks that an entry
    // is still unleased, so two instances claiming at once never lease the same entry, and each
    // reads back only the entries it leased itself.
    public async Task<IReadOnlyList<KaleidoOutboxEvent>> ClaimEventsAsync(int maxCount, TimeSpan lease, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcTicks;
        var leaseUntil = now + lease.Ticks;

        var due = await dbContext.OutboxEvents
            .AsNoTracking()
            .Where(x => !x.IsParked && x.NextAttemptUtc <= now && x.LeaseUntil <= now)
            .OrderBy(x => x.OccurredUtc)
            .Select(x => x.EventId)
            .Take(maxCount)
            .ToListAsync(cancellationToken);

        if (due.Count == 0)
        {
            return [];
        }

        await dbContext.OutboxEvents
            .Where(x => due.Contains(x.EventId) && !x.IsParked && x.LeaseUntil <= now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.LeaseOwner, Owner)
                    .SetProperty(x => x.LeaseUntil, leaseUntil),
                cancellationToken);

        var claimed = await dbContext.OutboxEvents
            .AsNoTracking()
            .Where(x => due.Contains(x.EventId) && x.LeaseOwner == Owner && x.LeaseUntil == leaseUntil)
            .OrderBy(x => x.OccurredUtc)
            .ToListAsync(cancellationToken);

        return [.. claimed.Select(x => x.ToOutboxEvent())];
    }

    // Only while this instance still holds the lease.
    public async Task CompleteEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcTicks;

        await dbContext.OutboxEvents
            .Where(x => x.EventId == eventId && x.LeaseOwner == Owner && x.LeaseUntil > now)
            .ExecuteDeleteAsync(cancellationToken);
    }

    // Only while this instance still holds the lease; releases it.
    public async Task FailEventAsync(Guid eventId, DateTimeOffset? retryAtUtc, string errorMessage, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcTicks;
        var lastError = errorMessage.Length > MaxErrorLength ? errorMessage[..MaxErrorLength] : errorMessage;
        var parked = retryAtUtc is null;
        var retryAt = retryAtUtc?.UtcTicks ?? now;

        await dbContext.OutboxEvents
            .Where(x => x.EventId == eventId && x.LeaseOwner == Owner && x.LeaseUntil > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Attempts, x => x.Attempts + 1)
                    .SetProperty(x => x.LastError, lastError)
                    .SetProperty(x => x.NextAttemptUtc, retryAt)
                    .SetProperty(x => x.IsParked, parked)
                    .SetProperty(x => x.LeaseOwner, (string?)null)
                    .SetProperty(x => x.LeaseUntil, 0L),
                cancellationToken);
    }

    // One row per relay instance, replaced at each heartbeat; rows of relays not seen for a week (stopped
    // instances: a restart is a new one) are removed.
    public async Task RecordRelayAsync(KaleidoOutboxRelay relay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(relay);

        var seen = relay.SeenUtc.UtcTicks;
        var instance = relay.InstanceId.ToString("N");

        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO OutboxRelays (InstanceId, ServiceName, Publisher, SeenUtc)
            VALUES ({instance}, {relay.ServiceName}, {relay.Publisher}, {seen})
            ON CONFLICT(InstanceId) DO UPDATE SET ServiceName = excluded.ServiceName, Publisher = excluded.Publisher, SeenUtc = excluded.SeenUtc
            """,
            cancellationToken);

        var forgotten = seen - RelayRetention.Ticks;
        await dbContext.OutboxRelays.Where(x => x.SeenUtc < forgotten).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<KaleidoOutboxStatus> GetStatusAsync(DateTimeOffset now, int backlogMaxCount, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(backlogMaxCount);
        var at = now.UtcTicks;
        var due = dbContext.OutboxEvents.AsNoTracking().Where(x => !x.IsParked && x.NextAttemptUtc <= at);
        var lastSeen = await dbContext.OutboxRelays.AsNoTracking().MaxAsync(x => (long?)x.SeenUtc, cancellationToken);
        var occurred = await due.Select(x => x.OccurredUtc)
            .Take(backlogMaxCount == int.MaxValue ? int.MaxValue : backlogMaxCount + 1)
            .ToListAsync(cancellationToken);
        long count = occurred.Count;
        if (backlogMaxCount == int.MaxValue && count == int.MaxValue &&
            await due.Skip(int.MaxValue).Take(1).AnyAsync(cancellationToken))
        {
            count++;
        }

        return new KaleidoOutboxStatus
        {
            LastRelaySeenUtc = lastSeen is { } seen ? new DateTimeOffset(seen, TimeSpan.Zero) : null,
            DueCount = count,
            OldestDueUtc = count > backlogMaxCount || count == 0
                ? null : new DateTimeOffset(occurred.Min(), TimeSpan.Zero),
        };
    }

    internal static readonly TimeSpan RelayRetention = TimeSpan.FromDays(7);

    // This instance's identity as lease owner.
    private string Owner => serviceOptions.InstanceId.ToString("N");
}

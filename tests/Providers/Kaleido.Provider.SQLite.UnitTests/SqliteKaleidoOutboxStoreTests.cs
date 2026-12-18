using Kaleido.Provider.SQLite.Entities;
using Kaleido.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Provider.SQLite.UnitTests;

public sealed class SqliteKaleidoOutboxStoreTests
    : Kaleido.UnitTests.SutFixture
{
    private static SqliteKaleidoContextDbContext CreateDbContext(IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<SqliteKaleidoContextDbContext>()
            .UseSqlite("DataSource=:memory:");

        if (interceptor is not null)
        {
            builder.AddInterceptors(interceptor);
        }

        var context = new SqliteKaleidoContextDbContext(builder.Options);
        context.Database.OpenConnection();
        context.Database.EnsureCreated();
        return context;
    }

    private static SqliteKaleidoContextDbContext CreateSharedDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<SqliteKaleidoContextDbContext>()
            .UseSqlite(connectionString)
            .Options;

        var context = new SqliteKaleidoContextDbContext(options);
        context.Database.OpenConnection();
        context.Database.EnsureCreated();
        return context;
    }

    // One clock for every instance of a test: leases and retries move only when the test advances it.
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));

    private SqliteKaleidoOutboxStore CreateSut(SqliteKaleidoContextDbContext dbContext, Guid? instanceId = null) =>
        new(dbContext, new KaleidoServiceOptions { ServiceName = "test-svc", InstanceId = instanceId ?? Guid.NewGuid() }, time);

    private KaleidoOutboxEvent Event(DateTimeOffset? occurredUtc = null)
    {
        var occurred = occurredUtc ?? time.GetUtcNow().AddSeconds(-1);

        return new KaleidoOutboxEvent
        {
            EventId = Guid.NewGuid(),
            EventType = "process.step-completed.v1",
            Payload = """{"eventType":"process.step-completed.v1"}""",
            OccurredUtc = occurred,
            NextAttemptUtc = occurred,
        };
    }

    [Fact]
    public async Task ClaimEventsAsync_TakesAtMostTheBatchOldestFirstAndNeverTwice()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext, Guid.NewGuid());
        var now = time.GetUtcNow();
        var oldest = Event(now.AddSeconds(-3));
        var middle = Event(now.AddSeconds(-2));
        await sut.AddAsync([Event(now.AddSeconds(-1)), middle, oldest], TestContext.Current.CancellationToken);

        var first = await sut.ClaimEventsAsync(2, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        var second = await sut.ClaimEventsAsync(2, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal([oldest.EventId, middle.EventId], first.Select(x => x.EventId));
        Assert.Single(second);
        Assert.Empty(await sut.ClaimEventsAsync(2, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ClaimEventsAsync_SkipsEntriesThatAreNotDueYet()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext);
        await sut.AddAsync([Event() with { NextAttemptUtc = time.GetUtcNow().AddMinutes(1) }], TestContext.Current.CancellationToken);

        Assert.Empty(await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
    }

    // Two instances on one database claiming at the same time: each entry goes to exactly one.
    [Fact]
    public async Task ClaimEventsAsync_FromTwoInstancesOnOneDatabase_NeverClaimsAnEntryTwice()
    {
        var connectionString = $"DataSource=file:{Guid.NewGuid():N}?mode=memory&cache=shared";
        using var first = CreateSharedDbContext(connectionString);
        using var second = CreateSharedDbContext(connectionString);
        var events = Enumerable.Range(0, 30).Select(i => Event(time.GetUtcNow().AddSeconds(-30 + i))).ToArray();
        await CreateSut(first).AddAsync(events, TestContext.Current.CancellationToken);
        var a = CreateSut(first, Guid.NewGuid());
        var b = CreateSut(second, Guid.NewGuid());

        var claimedByA = new List<Guid>();
        var claimedByB = new List<Guid>();

        for (var round = 0; round < 4; round++)
        {
            var claims = await Task.WhenAll(a.ClaimEventsAsync(5, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken), b.ClaimEventsAsync(5, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
            claimedByA.AddRange(claims[0].Select(x => x.EventId));
            claimedByB.AddRange(claims[1].Select(x => x.EventId));
        }

        Assert.Empty(claimedByA.Intersect(claimedByB));
        Assert.Equal(claimedByA.Count + claimedByB.Count, claimedByA.Concat(claimedByB).Distinct().Count());
        Assert.Equal(30, claimedByA.Count + claimedByB.Count);
    }

    [Fact]
    public async Task CompleteEventAsync_RemovesTheEntry()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext, Guid.NewGuid());
        var @event = Event();
        await sut.AddAsync([@event], TestContext.Current.CancellationToken);
        await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        await sut.CompleteEventAsync(@event.EventId, TestContext.Current.CancellationToken);

        Assert.Empty(await dbContext.OutboxEvents.AsNoTracking().ToListAsync());
    }

    // An instance whose lease expired must not remove an entry another instance has claimed since.
    [Fact]
    public async Task CompleteEventAsync_ByAnInstanceWhoseLeaseExpired_KeepsTheEntryOfTheNewOwner()
    {
        var connectionString = $"DataSource=file:{Guid.NewGuid():N}?mode=memory&cache=shared";
        using var first = CreateSharedDbContext(connectionString);
        using var second = CreateSharedDbContext(connectionString);
        var stale = CreateSut(first, Guid.NewGuid());
        var owner = CreateSut(second, Guid.NewGuid());
        var @event = Event();
        await stale.AddAsync([@event], TestContext.Current.CancellationToken);

        await stale.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(await owner.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));

        await stale.CompleteEventAsync(@event.EventId, TestContext.Current.CancellationToken);
        await stale.FailEventAsync(@event.EventId, retryAtUtc: null, "stale", TestContext.Current.CancellationToken);

        var entry = Assert.Single(await second.OutboxEvents.AsNoTracking().ToListAsync());
        Assert.False(entry.IsParked);
        Assert.Equal(0, entry.Attempts);
    }

    // Another instance claims the entry only once the lease has ended, not a tick before.
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    public async Task ClaimEventsAsync_ByAnotherInstance_AroundTheEndOfTheLease(int ticksFromTheEnd, int claimed)
    {
        var connectionString = $"DataSource=file:{Guid.NewGuid():N}?mode=memory&cache=shared";
        using var first = CreateSharedDbContext(connectionString);
        using var second = CreateSharedDbContext(connectionString);
        var holder = CreateSut(first, Guid.NewGuid());
        await holder.AddAsync([Event()], TestContext.Current.CancellationToken);
        await holder.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(ticksFromTheEnd));

        Assert.Equal(claimed, (await CreateSut(second, Guid.NewGuid()).ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken)).Count);
    }

    // A retry is due at its time, not a tick before.
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    public async Task ClaimEventsAsync_AroundTheRetryTime(int ticksFromTheRetry, int claimed)
    {
        using var db = CreateDbContext();
        var sut = CreateSut(db);
        var @event = Event();
        await sut.AddAsync([@event], TestContext.Current.CancellationToken);
        await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        var retryAt = time.GetUtcNow().AddSeconds(30);
        await sut.FailEventAsync(@event.EventId, retryAt, "broker down", TestContext.Current.CancellationToken);

        time.SetUtcNow(retryAt + TimeSpan.FromTicks(ticksFromTheRetry));

        Assert.Equal(claimed, (await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task FailEventAsync_CountsTheAttemptAndReleasesTheEntryForTheRetry()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext, Guid.NewGuid());
        var @event = Event();
        await sut.AddAsync([@event], TestContext.Current.CancellationToken);
        await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        await sut.FailEventAsync(@event.EventId, time.GetUtcNow().AddSeconds(-1), "broker down", TestContext.Current.CancellationToken);

        var retried = Assert.Single(await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.Equal(1, retried.Attempts);
        Assert.Equal("broker down", retried.LastError);
    }

    [Fact]
    public async Task FailEventAsync_WithoutARetryTime_ParksTheEntryAndKeepsIt()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext, Guid.NewGuid());
        var @event = Event();
        await sut.AddAsync([@event], TestContext.Current.CancellationToken);
        await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        await sut.FailEventAsync(@event.EventId, retryAtUtc: null, new string('x', 5000), TestContext.Current.CancellationToken);

        Assert.Empty(await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        var parked = Assert.Single(await dbContext.OutboxEvents.AsNoTracking().ToListAsync());
        Assert.True(parked.IsParked);
        Assert.Equal(SqliteKaleidoOutboxStore.MaxErrorLength, parked.LastError!.Length);
    }

    // The entries SqliteKaleidoContextStore adds with a save are rows of the same OutboxEvents table:
    // this store claims them like enqueued ones (the shared-database rule, ADR 0020).
    [Fact]
    public async Task ClaimEventsAsync_ClaimsARowWrittenWithASave()
    {
        using var dbContext = CreateDbContext();
        var @event = Event();
        dbContext.OutboxEvents.Add(@event.ToEntity());
        await dbContext.SaveChangesAsync();

        var claimed = Assert.Single(await CreateSut(dbContext).ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));

        Assert.Equal(@event.EventId, claimed.EventId);
        Assert.Equal(@event.Payload, claimed.Payload);
        Assert.Equal(@event.OccurredUtc, claimed.OccurredUtc);
    }

    [Fact]
    public async Task AddAsync_WithNullEvents_Throws()
    {
        using var dbContext = CreateDbContext();

        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateSut(dbContext).AddAsync(null!, TestContext.Current.CancellationToken));
    }

    // #552: services and versions share the outbox database; a relay claims every one's entries, each
    // with the writer it names, kept as given.
    [Fact]
    public async Task ClaimEventsAsync_ClaimsEveryServicesEntries_WithTheirWriter()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext);
        var orders = Event() with { ServiceName = "orders" };
        var returns = Event() with { ServiceName = "returns", ServiceVersion = "2" };
        await sut.AddAsync([orders, returns], TestContext.Current.CancellationToken);

        var claimed = await sut.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(
            [("orders", (string?)null), ("returns", "2")],
            claimed.Select(x => (x.ServiceName, x.ServiceVersion)).Order());
    }

    private KaleidoOutboxRelay Relay(Guid instanceId, DateTimeOffset seen) =>
        new() { InstanceId = instanceId, ServiceName = "outbox-relay", Publisher = "WarehousePublisher", SeenUtc = seen };

    // #552: one heartbeat row per relay instance, replaced each time; the latest is what the writers read.
    [Fact]
    public async Task RecordRelayAsync_ReplacesTheInstancesHeartbeat_AndGetStatusAsyncReportsTheLatest()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext);
        var instance = Guid.NewGuid();
        var now = time.GetUtcNow();

        await sut.RecordRelayAsync(Relay(instance, now.AddMinutes(-2)), TestContext.Current.CancellationToken);
        await sut.RecordRelayAsync(Relay(instance, now), TestContext.Current.CancellationToken);

        var row = await dbContext.OutboxRelays.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((instance.ToString("N"), "outbox-relay", "WarehousePublisher"), (row.InstanceId, row.ServiceName, row.Publisher));
        Assert.Equal(now, (await sut.GetStatusAsync(now, 10, TestContext.Current.CancellationToken)).LastRelaySeenUtc);
    }

    // A stopped instance never records again; its row is dropped once it is a week old.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task RecordRelayAsync_ForgetsRelaysNotSeenForTheRetention(long ticksBeyond, int kept)
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext);
        var now = time.GetUtcNow();

        await sut.RecordRelayAsync(Relay(Guid.NewGuid(), now - SqliteKaleidoOutboxStore.RelayRetention - TimeSpan.FromTicks(ticksBeyond)), TestContext.Current.CancellationToken);
        await sut.RecordRelayAsync(Relay(Guid.NewGuid(), now), TestContext.Current.CancellationToken);

        Assert.Equal(1 + kept, await dbContext.OutboxRelays.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetStatusAsync_CountsTheDueEntries_AndTheOldest_NotTheParkedOrTheFuture()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext);
        var now = time.GetUtcNow();
        var oldest = Event(now.AddMinutes(-3));
        var future = Event(now.AddMinutes(-4)) with { NextAttemptUtc = now.AddMinutes(1) };
        var parked = Event(now.AddMinutes(-5));
        await sut.AddAsync([parked], TestContext.Current.CancellationToken);
        Assert.Single(await sut.ClaimEventsAsync(1, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        await sut.FailEventAsync(parked.EventId, retryAtUtc: null, "gave up", TestContext.Current.CancellationToken);
        await sut.AddAsync([oldest, Event(now.AddMinutes(-1)), future], TestContext.Current.CancellationToken);

        var status = await sut.GetStatusAsync(now, 10, TestContext.Current.CancellationToken);

        Assert.Null(status.LastRelaySeenUtc);
        Assert.Equal(2, status.DueCount);
        Assert.Equal(oldest.OccurredUtc, status.OldestDueUtc);
        var maximum = await sut.GetStatusAsync(now, int.MaxValue, TestContext.Current.CancellationToken);
        Assert.Equal(2, maximum.DueCount);
        Assert.Equal(oldest.OccurredUtc, maximum.OldestDueUtc);
    }

    [Fact]
    public async Task GetStatusAsync_CapsCountAndSkipsOldestWhenOverThreshold()
    {
        using var dbContext = CreateDbContext();
        var sut = CreateSut(dbContext);
        var now = time.GetUtcNow();
        await sut.AddAsync([Event(now.AddHours(-2)), Event(now.AddMinutes(-2)), Event(now)], TestContext.Current.CancellationToken);

        var over = await sut.GetStatusAsync(now, 1, TestContext.Current.CancellationToken);
        var within = await sut.GetStatusAsync(now, 3, TestContext.Current.CancellationToken);

        Assert.Equal(2, over.DueCount);
        Assert.Null(over.OldestDueUtc);
        Assert.Equal(3, within.DueCount);
        Assert.Equal(now.AddHours(-2), within.OldestDueUtc);
    }

    // #552, several relays on one database, deterministically: instance A selects the due entries, and
    // before its UPDATE runs instance B leases the same ones. A's UPDATE re-checks the lease and A reads
    // back only what it leased itself, so it gets none of B's - the claim is a compare-and-set.
    [Fact]
    public async Task ClaimEventsAsync_WhenAnotherInstanceLeasesTheSameEntriesFirst_ReturnsNoneOfThem()
    {
        var connectionString = $"DataSource=file:{Guid.NewGuid():N}?mode=memory&cache=shared";
        using var keepAlive = CreateSharedDbContext(connectionString);
        using var other = CreateSharedDbContext(connectionString);
        var b = CreateSut(other, Guid.NewGuid());
        IReadOnlyList<KaleidoOutboxEvent> claimedByB = [];
        var race = new BeforeTheLeaseUpdate(async () => claimedByB = await b.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), CancellationToken.None));
        var options = new DbContextOptionsBuilder<SqliteKaleidoContextDbContext>().UseSqlite(connectionString).AddInterceptors(race).Options;
        using var first = new SqliteKaleidoContextDbContext(options);
        first.Database.OpenConnection();
        var a = CreateSut(first, Guid.NewGuid());
        await a.AddAsync([Event(), Event()], TestContext.Current.CancellationToken);

        var claimedByA = await a.ClaimEventsAsync(10, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        Assert.Equal(2, claimedByB.Count);
        Assert.Empty(claimedByA);
    }

    // Runs an action once, just before the claim's lease UPDATE executes.
    private sealed class BeforeTheLeaseUpdate(Func<Task> action) : DbCommandInterceptor
    {
        private int _fired;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"LeaseOwner\" =", StringComparison.Ordinal) && Interlocked.Exchange(ref _fired, 1) == 0)
            {
                await action();
            }

            return result;
        }
    }
}

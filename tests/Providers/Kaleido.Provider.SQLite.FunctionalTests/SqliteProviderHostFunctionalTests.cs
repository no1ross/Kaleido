using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Provider.SQLite.FunctionalTests;

public sealed class SqliteProviderHostFunctionalTests
{
    [Fact]
    public async Task FileBackedHost_AfterRestart_RetainsPinnedHandoffStateOpaqueReplayAndOutbox()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-sqlite-restart-{Guid.NewGuid():N}.db");
        try
        {
            Guid processId;
            var admission = Admission("orders:3:handoff");
            using (var before = BuildHost(path))
            {
                await EnsureCreatedAsync(before);
                await before.StartAsync(TestContext.Current.CancellationToken);
                using var scope = before.Services.CreateScope();
                var runtime = scope.ServiceProvider.GetRequiredService<IProcessorRuntime>();
                var handOff = await runtime.ExecuteAsync(ProcessRequest.ForStep(
                    new Handoffs.BeginHandoff { OrderId = "A-1" }), TestContext.Current.CancellationToken);
                processId = handOff.ProcessId;
                Assert.Equal(("3", "catalog", "2"), (handOff.ServiceVersion, handOff.TargetProcessorName, handOff.TargetProcessorVersion));
                var store = scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>();
                Assert.Null(await store.AdmitAsync(admission, TestContext.Current.CancellationToken));
                Assert.True(await store.CompleteAsync(admission with
                {
                    State = IdempotencyState.Completed,
                    Replay = new IdempotencyReplay("transport/binary-v1", [0, 255, 10]),
                }, TestContext.Current.CancellationToken));
                await before.StopAsync(TestContext.Current.CancellationToken);
            }

            using (var after = BuildHost(path))
            {
                await after.StartAsync(TestContext.Current.CancellationToken);
                using var scope = after.Services.CreateScope();
                var context = await scope.ServiceProvider.GetRequiredService<IProcessContextStore>()
                    .LoadAsync(new ProcessKey("orders", "3", processId), TestContext.Current.CancellationToken);
                var state = ProcessStateSnapshot.FromContext(Assert.IsType<ProcessContext>(context));
                Assert.Equal(("orders", "3", "catalog", "2"),
                    (state.ServiceName, state.ServiceVersion, state.TargetProcessorName, state.TargetProcessorVersion));
                var replay = await scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>()
                    .AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
                Assert.Equal(admission.AdmissionId, Assert.IsType<IdempotencyRecord>(replay).AdmissionId);
                Assert.Equal("transport/binary-v1", Assert.IsType<IdempotencyReplay>(replay.Replay).Format);
                Assert.Equal([0, 255, 10], replay.Replay.Payload);
                var events = await scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
                    .ClaimEventsAsync(20, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
                Assert.Contains(events, x => x.EventType == ProcessEventTypes.ProcessStepCompleted);
                await after.StopAsync(TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task StateAndOutboxWrites_WhenAProviderSessionRollsBack_KeepNeither()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-sqlite-rollback-{Guid.NewGuid():N}.db");
        try
        {
            using var host = BuildHost(path);
            await EnsureCreatedAsync(host);
            await host.StartAsync(TestContext.Current.CancellationToken);
            var processId = Guid.NewGuid();
            using (var writer = host.Services.CreateScope())
            {
                await using (await writer.ServiceProvider.GetRequiredService<IProcessTransactions>()
                    .BeginAsync(TestContext.Current.CancellationToken))
                {
                    await writer.ServiceProvider.GetRequiredService<IProcessContextStore>().SaveAsync(new ProcessContext
                    {
                        ProcessId = processId,
                        ProcessorName = "orders",
                        ProcessorVersion = "3",
                        State = ProcessExecutionState.Active,
                    }, TestContext.Current.CancellationToken);
                    await writer.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>().AddAsync(
                        [new KaleidoOutboxEvent
                        {
                            EventId = Guid.NewGuid(),
                            EventType = "test.rollback",
                            Payload = "{}",
                            ServiceName = "orders",
                            ServiceVersion = "3",
                            OccurredUtc = DateTimeOffset.UtcNow,
                        }], TestContext.Current.CancellationToken);
                }
            }

            using (var reader = host.Services.CreateScope())
            {
                Assert.Null(await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
                    .LoadAsync(new ProcessKey("orders", "3", processId), TestContext.Current.CancellationToken));
                Assert.Empty(await reader.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
                    .ClaimEventsAsync(20, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
            }

            await host.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task TheReadmeSequence_OnAFreshDatabase_SavesAndLoadsAProcess()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-sqlite-readme-{Guid.NewGuid():N}.db");
        try
        {
            Assert.False(File.Exists(path));
            using var host = BuildHost(path);
            await EnsureCreatedAsync(host);
            var created = new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "orders",
                ProcessorVersion = "3",
                State = ProcessExecutionState.Active,
            };

            using (var writer = host.Services.CreateScope())
            {
                var saved = await writer.ServiceProvider.GetRequiredService<IProcessContextStore>()
                    .SaveAsync(created, TestContext.Current.CancellationToken);
                Assert.Equal(1, saved.Version);
            }

            using (var reader = host.Services.CreateScope())
            {
                var loaded = await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
                    .LoadAsync(created.Key, TestContext.Current.CancellationToken);
                Assert.Equal(1, Assert.IsType<ProcessContext>(loaded).Version);
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task WithoutTheSchemaStep_TheFirstSaveFails()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-sqlite-no-schema-{Guid.NewGuid():N}.db");
        try
        {
            using var host = BuildHost(path);
            using var scope = host.Services.CreateScope();
            await Assert.ThrowsAsync<SqliteException>(() => scope.ServiceProvider.GetRequiredService<IProcessContextStore>()
                .SaveAsync(new ProcessContext
                {
                    ProcessId = Guid.NewGuid(),
                    ProcessorName = "orders",
                    ProcessorVersion = "3",
                    State = ProcessExecutionState.Active,
                }, TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task SharedMemoryDatabase_RemainsAvailableAcrossScopesUntilTheHostStops()
    {
        var connectionString = $"Data Source=kaleido-memory-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        using var host = BuildHostWithConnection(connectionString);
        using (var opening = host.Services.CreateScope())
        {
            var database = opening.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>().Database;
            await database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        }

        await EnsureCreatedAsync(host);
        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = "orders",
            ProcessorVersion = "3",
            State = ProcessExecutionState.Active,
        };

        using (var writer = host.Services.CreateScope())
        {
            await writer.ServiceProvider.GetRequiredService<IProcessContextStore>()
                .SaveAsync(context, TestContext.Current.CancellationToken);
        }

        using (var reader = host.Services.CreateScope())
        {
            var loaded = await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
                .LoadAsync(context.Key, TestContext.Current.CancellationToken);
            Assert.Equal(1, Assert.IsType<ProcessContext>(loaded).Version);
        }
    }

    [Fact]
    public async Task SharedMemoryDatabase_WhenTheHostIsDisposed_DoesNotSurviveAnotherHost()
    {
        var connectionString = $"Data Source=kaleido-memory-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = "orders",
            ProcessorVersion = "3",
            State = ProcessExecutionState.Active,
        };
        using (var first = BuildHostWithConnection(connectionString))
        {
            await EnsureCreatedAsync(first);
            using var writer = first.Services.CreateScope();
            await writer.ServiceProvider.GetRequiredService<IProcessContextStore>()
                .SaveAsync(context, TestContext.Current.CancellationToken);
        }

        using var second = BuildHostWithConnection(connectionString);
        await EnsureCreatedAsync(second);
        using var reader = second.Services.CreateScope();
        Assert.Null(await reader.ServiceProvider.GetRequiredService<IProcessContextStore>()
            .LoadAsync(context.Key, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FileBackedDatabase_UsesWriteAheadLogging()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-sqlite-wal-{Guid.NewGuid():N}.db");
        try
        {
            using (var initial = BuildHost(path))
            {
                await EnsureCreatedAsync(initial);
            }

            await using (var existing = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                await existing.OpenAsync(TestContext.Current.CancellationToken);
                using var rollbackJournal = existing.CreateCommand();
                rollbackJournal.CommandText = "PRAGMA journal_mode=DELETE";
                Assert.Equal("delete", (await rollbackJournal.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string)?.ToLowerInvariant());
            }

            using var host = BuildHost(path);
            using var scope = host.Services.CreateScope();
            var database = scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>().Database;
            await database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            using var command = database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA journal_mode";

            Assert.Equal("wal", (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string)?.ToLowerInvariant());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task SharedFile_ConcurrentServiceWriters_KeepEveryProcessAndOutboxEvent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-sqlite-writers-{Guid.NewGuid():N}.db");
        try
        {
            using var orders = BuildHost(path);
            using var returns = BuildHost(path, "returns");
            await EnsureCreatedAsync(orders);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task WriteAsync(IHost host, string serviceName)
            {
                await start.Task.WaitAsync(TestContext.Current.CancellationToken);
                using var scope = host.Services.CreateScope();
                var states = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();
                var events = scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>();
                for (var i = 0; i < 8; i++)
                {
                    var context = new ProcessContext
                    {
                        ProcessId = Guid.NewGuid(),
                        ProcessorName = serviceName,
                        ProcessorVersion = "3",
                        State = ProcessExecutionState.Active,
                    };
                    await states.SaveAsync(context, TestContext.Current.CancellationToken);
                    await events.AddAsync([new KaleidoOutboxEvent
                    {
                        EventId = context.ProcessId,
                        EventType = "test.writers",
                        Payload = "{}",
                        ServiceName = serviceName,
                        ServiceVersion = "3",
                        OccurredUtc = DateTimeOffset.UtcNow,
                    }], TestContext.Current.CancellationToken);
                }
            }

            var writes = Task.WhenAll(WriteAsync(orders, "orders"), WriteAsync(returns, "returns"));
            start.SetResult();
            await writes;
            using var reader = orders.Services.CreateScope();
            var claimed = await reader.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
                .ClaimEventsAsync(20, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            Assert.Equal(16, claimed.Count);
            Assert.Equal(16, claimed.Select(x => x.EventId).Distinct().Count());
            Assert.Equal(8, claimed.Count(x => x.ServiceName == "orders"));
            Assert.Equal(8, claimed.Count(x => x.ServiceName == "returns"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static void DeleteDatabase(string path)
    {
        SqliteConnection.ClearAllPools();
        File.Delete(path);
        File.Delete(path + "-wal");
        File.Delete(path + "-shm");
    }

    private static IdempotencyRecord Admission(string key)
    {
        var now = TimeProvider.System.GetUtcNow();
        return new IdempotencyRecord
        {
            Key = key,
            ProcessorName = "orders",
            ProcessorVersion = "3",
            AdmissionId = Guid.NewGuid(),
            RequestHash = "handoff-payload",
            State = IdempotencyState.InProgress,
            LeaseUntilUtc = now.AddMinutes(5),
            ExpiresUtc = now.AddHours(1),
        };
    }

    private static IHost BuildHost(string path, string serviceName = "orders") =>
        BuildHostWithConnection($"Data Source={path};Pooling=False", serviceName);

    private static IHost BuildHostWithConnection(string connectionString, string serviceName = "orders") => Host.CreateDefaultBuilder()
        .UseEnvironment("Production")
        .UseDefaultServiceProvider((_, options) =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        })
        .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:orders"] = connectionString,
        }))
        .ConfigureServices((context, services) => services.AddKaleido(context.Configuration, new()
        {
            ServiceName = serviceName,
            ServiceVersion = "3",
            Assemblies = [typeof(Handoffs.BeginHandoff).Assembly],
            TypeFilter = type => type.Namespace == typeof(Handoffs.BeginHandoff).Namespace,
        }).AddCapabilities().AddSqliteProviders("orders"))
        .Build();

    private static async Task EnsureCreatedAsync(IHost host)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>()
            .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }
}

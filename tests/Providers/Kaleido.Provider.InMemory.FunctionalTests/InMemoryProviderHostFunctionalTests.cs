using Kaleido.Process.Eventing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Provider.InMemory.FunctionalTests;

public sealed class InMemoryProviderHostFunctionalTests
{
    [Fact]
    public async Task OptedInBackgroundPurge_RemovesOnlyOldTerminalStateOfThisServiceAndItsRetiredVersions()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var cutoff = now.AddDays(-90);
        var clock = new FixedClock(now);
        using var host = Host.CreateDefaultBuilder()
            .UseEnvironment("Production")
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateOnBuild = true;
                options.ValidateScopes = true;
            })
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "orders",
                    ServiceVersion = "1",
                    Assemblies = [typeof(Orders.ReviewStep).Assembly],
                    TypeFilter = type => type.Namespace == typeof(Orders.ReviewStep).Namespace,
                }).AddCapabilities().AddInMemoryProviders().AddProcessPurge(new()
                {
                    RetiredVersions = ["0"],
                    BatchSize = 1,
                    MaxBatchesPerRun = 4,
                });
            }).Build();
        var complete = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "orders", ProcessorVersion = "1", State = ProcessExecutionState.Complete, UpdatedUtc = cutoff };
        var handedOff = complete with { ProcessId = Guid.NewGuid(), State = ProcessExecutionState.HandOff, TargetProcessorName = "returns" };
        var otherService = complete with { ProcessorName = "returns" };
        var otherVersion = complete with { ProcessorVersion = "0" };
        var active = complete with { State = ProcessExecutionState.Active, ProcessId = Guid.NewGuid() };
        var eventId = Guid.NewGuid();
        using (var seed = host.Services.CreateScope())
        {
            var store = seed.ServiceProvider.GetRequiredService<IProcessContextStore>();
            foreach (var context in new[] { complete, handedOff, otherVersion, otherService, active })
            {
                await store.SaveAsync(context, TestContext.Current.CancellationToken);
            }

            await seed.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>().AddAsync([new KaleidoOutboxEvent
            {
                EventId = eventId,
                EventType = ProcessEventTypes.ProcessCreated,
                Payload = "{}",
                ServiceName = "orders",
                ServiceVersion = "1",
                OccurredUtc = cutoff,
            }], TestContext.Current.CancellationToken);
        }

        await host.StartAsync(TestContext.Current.CancellationToken);
        await clock.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using (var read = host.Services.CreateScope())
        {
            var store = read.ServiceProvider.GetRequiredService<IProcessContextStore>();
            Assert.Null(await store.LoadAsync(complete.Key, TestContext.Current.CancellationToken));
            Assert.Null(await store.LoadAsync(otherVersion.Key, TestContext.Current.CancellationToken));
            Assert.NotNull(await store.LoadAsync(handedOff.Key, TestContext.Current.CancellationToken));
            Assert.NotNull(await store.LoadAsync(otherService.Key, TestContext.Current.CancellationToken));
            Assert.NotNull(await store.LoadAsync(active.Key, TestContext.Current.CancellationToken));
            var events = await read.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
                .ClaimEventsAsync(1, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            Assert.Equal(eventId, Assert.Single(events).EventId);
        }

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _waiting.Task;

        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromDays(1))
            {
                _waiting.TrySetResult();
            }

            return timer;
        }
    }

    [Fact]
    public async Task ExplicitMemoryChoice_StartsAComposedHostAndSharesRealStoresAcrossScopes()
    {
        using var host = Host.CreateDefaultBuilder()
            .UseEnvironment("Production")
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateOnBuild = true;
                options.ValidateScopes = true;
            })
            .ConfigureServices((context, services) => services.AddKaleido(context.Configuration, new()
            {
                ServiceName = "orders",
                ServiceVersion = "1",
                Assemblies = [typeof(Orders.ReviewStep).Assembly],
                TypeFilter = type => type.Namespace == typeof(Orders.ReviewStep).Namespace,
            }).AddCapabilities().AddInMemoryProviders())
            .Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        Guid processId;
        var now = host.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var admission = new IdempotencyRecord
        {
            Key = "orders:1:operation",
            ProcessorName = "orders",
            ProcessorVersion = "1",
            AdmissionId = Guid.NewGuid(),
            RequestHash = "one-operation",
            State = IdempotencyState.InProgress,
            LeaseUntilUtc = now.AddMinutes(5),
            ExpiresUtc = now.AddDays(1),
        };
        using (var first = host.Services.CreateScope())
        {
            var runtime = first.ServiceProvider.GetRequiredService<IProcessorRuntime>();
            var result = await runtime.ExecuteAsync(ProcessRequest.ForStep(new Orders.ReviewStep { OrderId = "A-1" }), TestContext.Current.CancellationToken);
            processId = result.ProcessId;
            Assert.Equal(StepExecutionStatus.Completed, Assert.Single(result.Steps).ExecutionStatus);
            Assert.Null(await first.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>()
                .AdmitAsync(admission, TestContext.Current.CancellationToken));
        }

        using (var second = host.Services.CreateScope())
        {
            var state = await second.ServiceProvider.GetRequiredService<IProcessContextStore>()
                .LoadAsync(new ProcessKey("orders", "1", processId), TestContext.Current.CancellationToken);
            Assert.Equal(processId, Assert.IsType<ProcessContext>(state).ProcessId);
            Assert.Equal(StepExecutionStatus.Completed, Assert.Single(state.Steps, x => x.StepName == nameof(Orders.ReviewStep)).Status);
            var retry = await second.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>()
                .AdmitAsync(admission with { AdmissionId = Guid.NewGuid() }, TestContext.Current.CancellationToken);
            Assert.Equal(admission.AdmissionId, Assert.IsType<IdempotencyRecord>(retry).AdmissionId);
            var events = await second.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>()
                .ClaimEventsAsync(20, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            Assert.NotEmpty(events);
        }

        await host.StopAsync(TestContext.Current.CancellationToken);
    }
}

using Kaleido.UnitTests;
using Microsoft.Extensions.Logging;

namespace Kaleido.Provider.InMemory.Storage.UnitTests;

public sealed class InMemoryProcessContextStoreTests
    : SutFixture
{
    private InMemoryProcessContextStore CreateSut(ILogger<InMemoryProcessContextStore>? logger = null) =>
        new(logger ?? new Mock<ILogger<InMemoryProcessContextStore>>().Object);

    private const string Processor = "test-processor";
    private const string OtherProcessor = "other-processor";
    private const string Version1 = "1";
    private const string Version2 = "2";

    [Fact]
    public async Task SaveAsync_WhenContextIsNull_Throws()
    {
        var store = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            store.SaveAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveAsync_WhenContextProvided_SavesContext()
    {
        var store = CreateSut();
        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = Processor,
            State = ProcessExecutionState.Active
        };

        await store.SaveAsync(context, CancellationToken.None);

        var loaded = await store.LoadAsync(context.Key, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal(context.ProcessId, loaded.ProcessId);
        Assert.Equal(Processor, loaded.ProcessorName);
        Assert.Equal(ProcessExecutionState.Active, loaded.State);
    }

    [Fact]
    public async Task LoadAsync_WhenContextNotExists_ReturnsNull()
    {
        var store = CreateSut();
        var processId = Guid.NewGuid();

        var loaded = await store.LoadAsync(new ProcessKey(Processor, null, processId), CancellationToken.None);

        Assert.Null(loaded);
    }

    [Fact]
    public async Task LoadAsync_WhenContextExists_ReturnsContext()
    {
        var store = CreateSut();
        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = Processor,
            State = ProcessExecutionState.Complete,
            Steps =
            [
                new StepContext
                {
                    StepName = "test-step",
                    Status = StepExecutionStatus.Completed,
                },
            ],
        };

        await store.SaveAsync(context, CancellationToken.None);
        var loaded = await store.LoadAsync(context.Key, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal(context.ProcessId, loaded.ProcessId);
        Assert.Single(loaded.Steps);
        Assert.Equal("test-step", loaded.Steps.First().StepName);
    }

    [Fact]
    public async Task SaveAsync_WhenContextAlreadyExists_Overwrites()
    {
        var store = CreateSut();
        var processId = Guid.NewGuid();

        var context1 = new ProcessContext
        {
            ProcessId = processId,
            ProcessorName = Processor,
            State = ProcessExecutionState.Active
        };

        var context2 = new ProcessContext
        {
            ProcessId = processId,
            ProcessorName = Processor,
            State = ProcessExecutionState.Complete
        };

        var saved = await store.SaveAsync(context1, CancellationToken.None);
        await store.SaveAsync(context2 with { Version = saved.Version }, CancellationToken.None);

        var loaded = await store.LoadAsync(new ProcessKey(Processor, null, processId), CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal(ProcessExecutionState.Complete, loaded.State);
    }

    [Fact]
    public async Task SaveAsync_WhenCancelled_ThrowsOperationCanceled()
    {
        var store = CreateSut();
        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = Processor
        };

        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            store.SaveAsync(context, cts.Token));
    }

    [Fact]
    public async Task LoadAsync_WhenCancelled_ThrowsOperationCanceled()
    {
        var store = CreateSut();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            store.LoadAsync(new ProcessKey(Processor, null, Guid.NewGuid()), cts.Token));
    }

    [Fact]
    public async Task SaveAsync_ReturnsTheContextWithTheNextVersion()
    {
        var store = CreateSut();
        var context = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = Processor };

        var first = await store.SaveAsync(context, CancellationToken.None);
        var second = await store.SaveAsync(first, CancellationToken.None);

        Assert.Equal(1, first.Version);
        Assert.Equal(2, second.Version);
        Assert.Equal(2, (await store.LoadAsync(context.Key, CancellationToken.None))!.Version);
    }

    [Fact]
    public async Task SaveAsync_WithAStaleVersion_ThrowsAConflictAndKeepsTheStoredState()
    {
        var store = CreateSut();
        var loaded = await store.SaveAsync(
            new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = Processor, State = ProcessExecutionState.Active },
            CancellationToken.None);

        await store.SaveAsync(loaded with { State = ProcessExecutionState.Complete }, CancellationToken.None);

        var exception = await Assert.ThrowsAsync<Kaleido.Process.Exceptions.ProcessConcurrencyException>(() =>
            store.SaveAsync(loaded with { State = ProcessExecutionState.BusinessFailure }, CancellationToken.None));

        Assert.Equal(loaded.ProcessId, exception.ProcessId);
        Assert.Equal(ProcessorErrorCodes.ProcessConflict, exception.Code);
        Assert.Equal(ProcessExecutionState.Complete, (await store.LoadAsync(loaded.Key, CancellationToken.None))!.State);
    }

    [Fact]
    public async Task SaveAsync_ANewProcessWhoseIdAlreadyExists_ThrowsAConflict()
    {
        var store = CreateSut();
        var context = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = Processor };
        await store.SaveAsync(context, CancellationToken.None);

        await Assert.ThrowsAsync<Kaleido.Process.Exceptions.ProcessConcurrencyException>(() =>
            store.SaveAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task Constructor_WarnsOnce_AndEachSaveLogsAtDebug()
    {
        var logger = new Mock<ILogger<InMemoryProcessContextStore>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        var store = CreateSut(logger.Object);
        await store.SaveAsync(NewProcess(), TestContext.Current.CancellationToken);

        var levels = logger.Invocations.Where(x => x.Method.Name == nameof(ILogger.Log)).Select(x => (LogLevel)x.Arguments[0]).ToList();
        Assert.Equal([LogLevel.Warning, LogLevel.Debug], levels);
        Assert.Contains("InMemoryProcessContextStore is active", logger.Invocations.First(x => x.Method.Name == nameof(ILogger.Log)).Arguments[2].ToString());
    }

    private static ProcessContext NewProcess() =>
        new() { ProcessId = Guid.NewGuid(), ProcessorName = Processor };

    // A hand-off keeps the process id: another processor's process under it is another process (#552).
    [Fact]
    public async Task AnotherProcessorsProcessUnderTheSameId_IsAnotherProcess()
    {
        var store = CreateSut();
        var origin = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = Processor };
        var target = origin with { ProcessorName = OtherProcessor, State = ProcessExecutionState.Complete };

        await store.SaveAsync(origin, CancellationToken.None);
        await store.SaveAsync(target, CancellationToken.None);

        Assert.Equal(ProcessExecutionState.Active, (await store.LoadAsync(origin.Key, CancellationToken.None))!.State);
        Assert.Equal(ProcessExecutionState.Complete, (await store.LoadAsync(target.Key, CancellationToken.None))!.State);
    }

    [Fact]
    public async Task PurgeEndedAsync_RespectsStateCutoffScopeAndBatchLimit()
    {
        var store = CreateSut();
        var cutoff = new DateTimeOffset(2026, 9, 20, 12, 0, 0, TimeSpan.Zero);
        var complete = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = Processor, ProcessorVersion = Version1, State = ProcessExecutionState.Complete, UpdatedUtc = cutoff };
        var failed = complete with { ProcessId = Guid.NewGuid(), State = ProcessExecutionState.BusinessFailure };
        var handoff = complete with { ProcessId = Guid.NewGuid(), State = ProcessExecutionState.HandOff };
        var active = complete with { ProcessId = Guid.NewGuid(), State = ProcessExecutionState.Active };
        var newer = complete with { ProcessId = Guid.NewGuid(), UpdatedUtc = cutoff.AddTicks(1) };
        var otherVersion = complete with { ProcessorVersion = Version2 };
        var otherService = complete with { ProcessorName = OtherProcessor };
        var legacy = complete with { ProcessorVersion = null };
        var rows = new[] { complete, failed, handoff, active, newer, otherVersion, otherService, legacy };
        foreach (var row in rows)
        {
            await store.SaveAsync(row, TestContext.Current.CancellationToken);
        }

        var scope = new ProcessStoreScope(Processor, Version1);
        Assert.Equal(1, await store.PurgeEndedAsync(scope, cutoff, 1, TestContext.Current.CancellationToken));
        Assert.Equal(1, await store.PurgeEndedAsync(scope, cutoff, 10, TestContext.Current.CancellationToken));
        Assert.Equal(0, await store.PurgeEndedAsync(scope, cutoff, 10, TestContext.Current.CancellationToken));

        Assert.Null(await store.LoadAsync(complete.Key, TestContext.Current.CancellationToken));
        Assert.Null(await store.LoadAsync(failed.Key, TestContext.Current.CancellationToken));
        foreach (var retained in rows.Skip(2))
        {
            Assert.NotNull(await store.LoadAsync(retained.Key, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task PurgeEndedAsync_RejectsInvalidLimitAndCancellation()
    {
        var store = CreateSut();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.PurgeEndedAsync(new ProcessStoreScope(Processor, Version1), DateTimeOffset.UtcNow, 0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.PurgeEndedAsync(new ProcessStoreScope(Processor, Version1), DateTimeOffset.UtcNow, 1001, TestContext.Current.CancellationToken));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.PurgeEndedAsync(new ProcessStoreScope(Processor, Version1), DateTimeOffset.UtcNow, 1, cancellation.Token));
    }

    // A process of one version is not found by another (#552).
    [Fact]
    public async Task AProcessOfOneVersion_IsNotFoundByAnother()
    {
        var store = CreateSut();
        var v1 = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = Processor, ProcessorVersion = Version1 };

        await store.SaveAsync(v1, CancellationToken.None);

        Assert.Null(await store.LoadAsync(v1.Key with { ProcessorVersion = Version2 }, CancellationToken.None));
        Assert.Null(await store.LoadAsync(v1.Key with { ProcessorVersion = null }, CancellationToken.None));
        Assert.NotNull(await store.LoadAsync(v1.Key, CancellationToken.None));
    }
}

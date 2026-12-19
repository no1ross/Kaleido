using Kaleido.Exceptions;
using Kaleido.UnitTests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Process.UnitTests;

public sealed class ProcessorPurgeServiceTests : SutFixture
{
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private readonly TimerObservingClock _time = new(Start, TimeSpan.FromDays(1));
    private readonly Mock<IProcessContextStore> _store = new();
    private readonly Mock<IServiceScopeFactory> _scopes = new();
    private readonly Mock<ILogger<ProcessorPurgeService>> _logger = new();

    public ProcessorPurgeServiceTests()
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(x => x.GetService(typeof(IProcessContextStore))).Returns(_store.Object);
        var scope = new Mock<IServiceScope>();
        scope.SetupGet(x => x.ServiceProvider).Returns(provider.Object);
        _scopes.Setup(x => x.CreateScope()).Returns(scope.Object);
    }

    private ProcessorPurgeService CreateSut(KaleidoProcessPurgeOptions? options = null) =>
        new(_scopes.Object, new KaleidoServiceOptions { ServiceName = "orders", ServiceVersion = "2" },
            options ?? new KaleidoProcessPurgeOptions(), _time, _logger.Object);

    [Fact]
    public async Task PurgeDueAsync_UsesRoundRobinServiceVersionScopesAndOneGlobalBatchBudget()
    {
        var calls = new List<(ProcessStoreScope Scope, DateTimeOffset Cutoff, int Limit)>();
        _store.Setup(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessStoreScope scope, DateTimeOffset cutoff, int limit, CancellationToken _) =>
            {
                calls.Add((scope, cutoff, limit));
                return limit;
            });
        var options = new KaleidoProcessPurgeOptions { RetiredVersions = ["1", "0"], BatchSize = 2, MaxBatchesPerRun = 4 };

        var count = await CreateSut(options).PurgeDueAsync(TestContext.Current.CancellationToken);

        Assert.Equal(8, count);
        Assert.Equal(["2", "1", "0", "2"], calls.Select(x => x.Scope.ProcessorVersion));
        Assert.All(calls, call => Assert.Equal(("orders", Start.AddDays(-90), 2), (call.Scope.ProcessorName, call.Cutoff, call.Limit)));
    }

    [Fact]
    public async Task PurgeDueAsync_StopsReadingAScopeWhenFewerThanABatchWereRemoved()
    {
        _store.Setup(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var count = await CreateSut(new KaleidoProcessPurgeOptions { RetiredVersions = ["1"], BatchSize = 2 }).PurgeDueAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, count);
        _store.Verify(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), 2, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(501)]
    public async Task PurgeDueAsync_InvalidProviderCountIsRejected(int returned)
    {
        _store.Setup(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(returned);
        var error = await Assert.ThrowsAsync<KaleidoFrameworkException>(() => CreateSut().PurgeDueAsync(TestContext.Current.CancellationToken));
        Assert.Equal(FrameworkErrorCodes.TypeMismatch, error.Code);
    }

    [Fact]
    public async Task PurgeDueAsync_CanceledBeforeTheStoreCall_Stops()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().PurgeDueAsync(canceled.Token));
        _store.Verify(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BackgroundWorker_PurgesImmediatelyThenOnlyOnTheNextFakeDay()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _store.Setup(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => (Interlocked.Increment(ref calls) == 1 ? first : second).TrySetResult())
            .ReturnsAsync(0);
        var sut = CreateSut();
        await sut.StartAsync(TestContext.Current.CancellationToken);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(second.Task.IsCompleted);
        await _time.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromDays(1));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await sut.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(sut.ExecuteTask?.IsCompletedSuccessfully);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task BackgroundWorker_AFailedSweepRetriesWithoutLoggingStoreDetails()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        _logger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true);
        _store.Setup(x => x.PurgeEndedAsync(It.IsAny<ProcessStoreScope>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    first.TrySetResult();
                    return Task.FromException<int>(new InvalidOperationException("private connection string"));
                }

                second.TrySetResult();
                return Task.FromResult(0);
            });
        var sut = CreateSut();
        await sut.StartAsync(TestContext.Current.CancellationToken);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await _time.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var warnings = _logger.Invocations.Where(x => x.Method.Name == nameof(ILogger.Log))
            .Select(x => x.Arguments[2]?.ToString()).ToArray();
        Assert.Contains(warnings, x => x?.Contains(nameof(InvalidOperationException), StringComparison.Ordinal) == true);
        Assert.DoesNotContain(warnings, x => x?.Contains("private connection string", StringComparison.Ordinal) == true);
        _time.Advance(TimeSpan.FromDays(1));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await sut.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, attempts);
        Assert.True(sut.ExecuteTask?.IsCompletedSuccessfully);
    }

    private sealed class TimerObservingClock(DateTimeOffset start, TimeSpan observed) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => _waiting.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == observed)
            {
                _waiting.TrySetResult();
            }

            return timer;
        }
    }
}

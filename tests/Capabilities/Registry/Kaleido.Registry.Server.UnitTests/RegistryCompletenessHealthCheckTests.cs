using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Server.UnitTests;

public sealed class RegistryCompletenessHealthCheckTests : SutFixture
{
    private readonly Mock<IRegistryHealthView> source = new();
    private readonly Mock<IRegistryHealthExpectations> expectations = new();
    private readonly Mock<IKaleidoHealthTransitionRecorder> transitions = new();
    private readonly ObservedClock time = new(RegistryTestData.Start);

    public RegistryCompletenessHealthCheckTests()
    {
        expectations.Setup(x => x.ApprovedServices).Returns([]);
        expectations.Setup(x => x.IsValid).Returns(true);
    }
    private static readonly RegistryContractDescriptor Contract = new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static RegistrySnapshot Snapshot => new() { GeneratedAt = RegistryTestData.Start };

    private RegistryCompletenessHealthCheck CreateSut() => new(source.Object, new KaleidoRegistryOptions { HeartbeatInterval = TimeSpan.FromSeconds(5) }, time, [expectations.Object], transitions.Object);

    private static RegistryServiceStatus Status(string version, string status, int unknown = 0) => new()
    {
        Service = new ServiceReference { Name = "radiology", Version = version },
        Availability = new AvailabilityDefinition { Status = status },
        UnknownInstances = unknown,
    };

    private void View(RegistryServiceStatus[] services, MissingServiceDefinition[] missing)
    {
        var document = new RegistryDocument
        {
            Contract = Contract,
            Snapshot = Snapshot,
            Diagnostics = new RegistryDiagnostics { MissingServices = missing },
        };
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RegistryView(document, document, new RegistryStatusDocument
            {
                Contract = Contract,
                Snapshot = Snapshot,
                Services = services,
            }, new RegistryAvailabilityDocument { Contract = Contract, Snapshot = Snapshot, AvailabilityIntervalMilliseconds = 5000 }));
    }

    private static Task<HealthCheckResult> CheckAsync(RegistryCompletenessHealthCheck sut) =>
        sut.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task ProbeBeforeBackgroundRefresh_IsDegradedAndDoesNotReadTheSource()
    {
        var result = await CheckAsync(CreateSut());
        Assert.Equal(HealthStatus.Degraded, result.Status);
        source.Verify(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory]
    [InlineData(RegistryAvailabilityNames.Available, HealthStatus.Healthy)]
    [InlineData(RegistryAvailabilityNames.Degraded, HealthStatus.Degraded)]
    [InlineData(RegistryAvailabilityNames.Unknown, HealthStatus.Degraded)]
    [InlineData(RegistryAvailabilityNames.Unavailable, HealthStatus.Unhealthy)]
    public async Task Refresh_ClassifiesEveryRegisteredVersion(string availability, HealthStatus expected)
    {
        View([Status("1", availability)], []);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected, (await CheckAsync(sut)).Status);
        source.Verify(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task MissingExpectedVersion_IsUnhealthyAndDoesNotPublishNames()
    {
        View([Status("1", RegistryAvailabilityNames.Unknown, 2)],
            [new MissingServiceDefinition { Service = new MissingServiceReference { Name = "clinic", Version = "3" }, Reason = "expected" }]);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        var result = await CheckAsync(sut);
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal(2, result.Data["unconfirmedInstances"]);
        Assert.Equal(1, result.Data["missing"]);
        Assert.Equal(1, result.Data["unknown"]);
        Assert.DoesNotContain("clinic", result.Description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("radiology", result.Description, StringComparison.OrdinalIgnoreCase);
        Assert.All(result.Data.Values, value => Assert.IsType<int>(value));
    }

    [Fact]
    public async Task RouterApprovedVersionWithoutRegistration_IsUnhealthyWithoutAProbe()
    {
        View([], []);
        expectations.Setup(x => x.ApprovedServices).Returns([("member", "1")]);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        var result = await CheckAsync(sut);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal(1, result.Data["missing"]);
        Assert.DoesNotContain("member", result.Description, StringComparison.Ordinal);
        source.Verify(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("2", 1)]
    [InlineData("3", 2)]
    public async Task RouterExpectation_IsDistinctFromOtherMissingVersions(string? missingVersion, int expected)
    {
        View([Status("1", RegistryAvailabilityNames.Available)],
            [new MissingServiceDefinition { Service = new MissingServiceReference { Name = "member", Version = missingVersion }, Reason = "expected" }]);
        expectations.Setup(x => x.ApprovedServices).Returns([("member", "2"), ("RADIOLOGY", "1")]);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        var result = await CheckAsync(sut);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal(expected, result.Data["missing"]);
    }

    [Fact]
    public async Task InvalidRouterApprovals_AreUnhealthyWithoutAnOriginInTheResult()
    {
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        expectations.Setup(x => x.IsValid).Returns(false);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        var result = await CheckAsync(sut);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.DoesNotContain("http", result.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BackgroundStatus_LogsOnlyAcceptedChangesBeforeAnyHealthProbe()
    {
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        View([Status("1", RegistryAvailabilityNames.Unavailable)], []);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        transitions.Verify(x => x.Record(RegistryCompletenessHealthCheck.Name, HealthStatus.Unhealthy), Times.Once);
    }

    [Fact]
    public async Task FailedRefresh_ReplacesPreviousHealthWithoutLeakingTheException()
    {
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        var sut = CreateSut();
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("secret origin"));
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        var result = await CheckAsync(sut);
        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.DoesNotContain("secret origin", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OlderClassifiedView_CannotOverwriteANewerPublishedGeneration()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        expectations.Setup(x => x.ApprovedServices).Returns(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }

            return [];
        });
        View([Status("1", RegistryAvailabilityNames.Unavailable)], []);
        var sut = CreateSut();
        var slow = Task.Run(() => sut.RefreshAsync(TestContext.Current.CancellationToken));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        try
        {
            View([Status("1", RegistryAvailabilityNames.Available)], []);
            await sut.RefreshAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            release.TrySetResult();
        }

        await slow;
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync(sut)).Status);
    }

    [Fact]
    public async Task PendingRead_DoesNotStartOverlappingRefresh_AndNextTickCanPublishNewView()
    {
        View([Status("1", RegistryAvailabilityNames.Unavailable)], []);
        var first = new TaskCompletionSource<RegistryView>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldView = await source.Object.GetHealthViewAsync(TestContext.Current.CancellationToken);
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>())).Returns(first.Task);
        var sut = CreateSut();
        var slow = sut.RefreshAsync(TestContext.Current.CancellationToken);
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        source.Verify(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        first.SetResult(oldView);
        await slow;
        Assert.Equal(HealthStatus.Unhealthy, (await CheckAsync(sut)).Status);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync(sut)).Status);
    }

    [Fact]
    public async Task Disposal_DoesNotWaitForeverForANonCooperativeStoreRead()
    {
        var pending = new TaskCompletionSource<RegistryView>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>())).Returns(pending.Task);
        var sut = CreateSut();
        await sut.StartAsync(TestContext.Current.CancellationToken);

        var disposing = sut.DisposeAsync().AsTask();
        time.Advance(TimeSpan.FromSeconds(2));
        await disposing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        pending.SetCanceled();
    }

    [Fact]
    public async Task BackgroundRefresh_UsesHeartbeatIntervalOnTheFakeClock()
    {
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref calls) == 2)
                {
                    second.TrySetResult();
                }
            })
            .ReturnsAsync(() => new RegistryView(new RegistryDocument { Contract = Contract, Snapshot = Snapshot, Diagnostics = new RegistryDiagnostics() },
                new RegistryDocument { Contract = Contract, Snapshot = Snapshot, Diagnostics = new RegistryDiagnostics() },
                new RegistryStatusDocument { Contract = Contract, Snapshot = Snapshot, Services = [Status("1", RegistryAvailabilityNames.Available)] },
                new RegistryAvailabilityDocument { Contract = Contract, Snapshot = Snapshot, AvailabilityIntervalMilliseconds = 5000 }));
        var sut = CreateSut();
        await sut.StartAsync(TestContext.Current.CancellationToken);
        await time.TimerReady.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        time.Advance(TimeSpan.FromSeconds(5) - TimeSpan.FromTicks(1));
        Assert.Equal(1, calls);
        time.Advance(TimeSpan.FromTicks(1));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await sut.StopAsync(CancellationToken.None);
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync(sut)).Status);
    }

    [Fact]
    public async Task HostShutdown_WaitsForUnderlyingReadToReleaseItsResources()
    {
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        var view = await source.Object.GetHealthViewAsync(TestContext.Current.CancellationToken);
        source.Invocations.Clear();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<RegistryView>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()))
            .Callback(() => entered.TrySetResult()).Returns(release.Task);
        var sut = CreateSut();
        await sut.StartAsync(TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var stop = sut.StopAsync(CancellationToken.None);
        Assert.False(stop.IsCompleted);
        Assert.Equal(HealthStatus.Degraded, (await CheckAsync(sut)).Status);
        release.SetResult(view);
        await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        source.Verify(x => x.GetHealthViewAsync(It.Is<CancellationToken>(token => !token.CanBeCanceled)), Times.Once());
    }

    [Fact]
    public async Task DisposalWithoutStop_WaitsForUnderlyingReadToReleaseItsResources()
    {
        View([Status("1", RegistryAvailabilityNames.Available)], []);
        var view = await source.Object.GetHealthViewAsync(TestContext.Current.CancellationToken);
        source.Invocations.Clear();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<RegistryView>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()))
            .Callback(() => entered.TrySetResult()).Returns(release.Task);
        var sut = CreateSut();
        await sut.StartAsync(TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var disposal = sut.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);
        release.SetResult(view);
        await disposal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        source.Verify(x => x.GetHealthViewAsync(It.Is<CancellationToken>(token => !token.CanBeCanceled)), Times.Once());
    }

    [Fact]
    public async Task NonCooperativeRead_DoesNotBlockTheProbe()
    {
        source.Setup(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<RegistryView>().Task);
        var sut = CreateSut();
        using var stopRefresh = new CancellationTokenSource();
        var refresh = sut.RefreshAsync(stopRefresh.Token);
        Assert.Equal(HealthStatus.Degraded, (await CheckAsync(sut)).Status);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        source.Verify(x => x.GetHealthViewAsync(It.IsAny<CancellationToken>()), Times.Once());
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.RefreshAsync(stopped.Token));
        Assert.False(refresh.IsCompleted);
        stopRefresh.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
    }

    private sealed class ObservedClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task TimerReady => ready.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(5))
            {
                ready.TrySetResult();
            }

            return timer;
        }
    }
}

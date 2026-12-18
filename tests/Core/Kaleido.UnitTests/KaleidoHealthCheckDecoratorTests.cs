using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.UnitTests;

public sealed class KaleidoHealthCheckDecoratorTests : SutFixture
{
    private static KaleidoHealthCheckDecorator CreateSut(
        IHealthCheck inner, IKaleidoHealthTransitionRecorder recorder,
        HealthStatus failureStatus = HealthStatus.Degraded) =>
        new(inner, "kaleido-test", failureStatus, recorder);

    [Fact]
    public async Task CheckHealthAsync_PreservesResultAndRecordsOnlyStatus()
    {
        var inner = new Mock<IHealthCheck>();
        var recorder = new Mock<IKaleidoHealthTransitionRecorder>();
        var result = new HealthCheckResult(HealthStatus.Unhealthy, "credential-secret",
            new TimeoutException("credential-secret"), new Dictionary<string, object> { ["password"] = "credential-secret" });
        inner.Setup(x => x.CheckHealthAsync(It.IsAny<HealthCheckContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        var sut = CreateSut(inner.Object, recorder.Object);

        var actual = await sut.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(result, actual);
        recorder.Verify(x => x.Record("kaleido-test", HealthStatus.Unhealthy), Times.Once);
    }

    [Fact]
    public async Task CheckHealthAsync_ThrownFailurePropagatesAndRecordsConfiguredStatus()
    {
        var inner = new Mock<IHealthCheck>();
        var recorder = new Mock<IKaleidoHealthTransitionRecorder>();
        var error = new TimeoutException("secret");
        inner.Setup(x => x.CheckHealthAsync(It.IsAny<HealthCheckContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);
        var sut = CreateSut(inner.Object, recorder.Object);

        var actual = await Assert.ThrowsAsync<TimeoutException>(() => sut.CheckHealthAsync(new HealthCheckContext()));

        Assert.Same(error, actual);
        recorder.Verify(x => x.Record("kaleido-test", HealthStatus.Degraded), Times.Once);
    }

    [Fact]
    public async Task CheckHealthAsync_CallerCancellationPropagatesWithoutRecording()
    {
        var inner = new Mock<IHealthCheck>();
        var recorder = new Mock<IKaleidoHealthTransitionRecorder>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        inner.Setup(x => x.CheckHealthAsync(It.IsAny<HealthCheckContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var sut = CreateSut(inner.Object, recorder.Object);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            sut.CheckHealthAsync(new HealthCheckContext(), cancellation.Token));

        recorder.Verify(x => x.Record(It.IsAny<string>(), It.IsAny<HealthStatus>()), Times.Never);
    }

    [Fact]
    public async Task CheckHealthAsync_DownstreamCancellationWithoutCallerCancellationIsFailure()
    {
        var inner = new Mock<IHealthCheck>();
        var recorder = new Mock<IKaleidoHealthTransitionRecorder>();
        inner.Setup(x => x.CheckHealthAsync(It.IsAny<HealthCheckContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var sut = CreateSut(inner.Object, recorder.Object);

        await Assert.ThrowsAsync<OperationCanceledException>(() => sut.CheckHealthAsync(new HealthCheckContext()));

        recorder.Verify(x => x.Record("kaleido-test", HealthStatus.Degraded), Times.Once);
    }
}

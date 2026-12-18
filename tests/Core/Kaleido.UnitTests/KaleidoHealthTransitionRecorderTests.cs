using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace Kaleido.UnitTests;

public sealed class KaleidoHealthTransitionRecorderTests : SutFixture
{
    private static KaleidoHealthTransitionRecorder CreateSut(ILogger<KaleidoHealthTransitionRecorder> logger) => new(logger);

    [Fact]
    public void Record_LogsOnlyTransitionsAtTheAppropriateLevel()
    {
        var logger = new Mock<ILogger<KaleidoHealthTransitionRecorder>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var sut = CreateSut(logger.Object);

        sut.Record("kaleido-store", HealthStatus.Healthy);
        sut.Record("kaleido-store", HealthStatus.Degraded);
        sut.Record("kaleido-store", HealthStatus.Degraded);
        sut.Record("kaleido-store", HealthStatus.Unhealthy);
        sut.Record("kaleido-store", HealthStatus.Healthy);
        sut.Record("kaleido-store", HealthStatus.Healthy);

        var entries = logger.Invocations.Where(x => x.Method.Name == nameof(ILogger.Log)).ToArray();
        Assert.Equal(3, entries.Length);
        Assert.Equal([LogLevel.Warning, LogLevel.Warning, LogLevel.Information],
            entries.Select(x => (LogLevel)x.Arguments[0]).ToArray());
        Assert.Contains("Healthy to Degraded", entries[0].Arguments[2]?.ToString());
        Assert.Contains("Degraded to Unhealthy", entries[1].Arguments[2]?.ToString());
        Assert.Contains("Unhealthy to Healthy", entries[2].Arguments[2]?.ToString());
    }

    [Fact]
    public void Record_ConcurrentFailureEmitsOnlyOneWarning()
    {
        var logger = new Mock<ILogger<KaleidoHealthTransitionRecorder>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var sut = CreateSut(logger.Object);

        Parallel.For(0, 100, _ => sut.Record("kaleido-store", HealthStatus.Unhealthy));

        Assert.Single(logger.Invocations, x => x.Method.Name == nameof(ILogger.Log));
    }

    [Fact]
    public void Record_TracksNamesIndependently()
    {
        var logger = new Mock<ILogger<KaleidoHealthTransitionRecorder>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var sut = CreateSut(logger.Object);

        sut.Record("one", HealthStatus.Unhealthy);
        sut.Record("two", HealthStatus.Degraded);

        Assert.Equal(2, logger.Invocations.Count(x => x.Method.Name == nameof(ILogger.Log)));
    }
}

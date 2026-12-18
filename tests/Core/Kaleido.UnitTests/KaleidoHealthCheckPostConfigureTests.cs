using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.UnitTests;

public sealed class KaleidoHealthCheckPostConfigureTests : SutFixture
{
    private static KaleidoHealthCheckPostConfigure CreateSut(IKaleidoHealthTransitionRecorder recorder) => new(recorder);

    [Fact]
    public async Task PostConfigure_WrapsOnlyTaggedChecksAndPreservesRegistrationMetadataAndFactoryScope()
    {
        var inner = new Mock<IHealthCheck>();
        inner.Setup(x => x.CheckHealthAsync(It.IsAny<HealthCheckContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HealthCheckResult.Healthy());
        var recorder = new Mock<IKaleidoHealthTransitionRecorder>();
        var provider = new Mock<IServiceProvider>();
        var original = new HealthCheckRegistration("kaleido-test", scoped =>
        {
            Assert.Same(provider.Object, scoped);
            return inner.Object;
        }, HealthStatus.Degraded, ["kaleido", "ready"], TimeSpan.FromSeconds(3));
        var other = new HealthCheckRegistration("application", _ => inner.Object,
            HealthStatus.Unhealthy, ["ready"], TimeSpan.FromSeconds(1));
        var options = new HealthCheckServiceOptions();
        options.Registrations.Add(original);
        options.Registrations.Add(other);
        var sut = CreateSut(recorder.Object);

        sut.PostConfigure(null, options);

        var wrapped = options.Registrations.ElementAt(0);
        Assert.NotSame(original, wrapped);
        Assert.Same(other, options.Registrations.ElementAt(1));
        Assert.Equal(original.Name, wrapped.Name);
        Assert.Equal(original.FailureStatus, wrapped.FailureStatus);
        Assert.Equal(original.Tags, wrapped.Tags);
        Assert.Equal(original.Timeout, wrapped.Timeout);
        Assert.Equal(2, options.Registrations.Count);
        var check = wrapped.Factory(provider.Object);
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, result.Status);
        recorder.Verify(x => x.Record("kaleido-test", HealthStatus.Healthy), Times.Once);
    }
}

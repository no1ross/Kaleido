using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.Http.Client.UnitTests;

public sealed class KaleidoLocalRegistryWarmupTests : SutFixture
{
    private readonly Mock<IServiceScopeFactory> scopes = new();
    private readonly Mock<IServiceScope> scope = new();
    private readonly Mock<IServiceProvider> provider = new();
    private readonly Mock<IKaleidoRegistryTargetResolver> resolver = new();
    private readonly TimerObservingClock time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    public KaleidoLocalRegistryWarmupTests()
    {
        scopes.Setup(x => x.CreateScope()).Returns(scope.Object);
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
        provider.Setup(x => x.GetService(typeof(IKaleidoRegistryTargetResolver))).Returns(resolver.Object);
    }

    private KaleidoLocalRegistryWarmup CreateSut() => new(scopes.Object, new KaleidoClientOptions
    {
        Targets = [new KaleidoDirectTargetOptions { ServiceName = "member", ServiceVersion = "1", BaseUrl = "https://member.test/" }],
    }, time, Mock.Of<ILogger<KaleidoLocalRegistryWarmup>>());

    private static KaleidoRegistryTarget Target()
    {
        var route = new RegistryTransportRoute { Transport = "http", GatewayRoute = "/" };
        return new KaleidoRegistryTarget(new KaleidoRegistry(),
            new RegistryServiceAvailability { ServiceName = "member", ServiceVersion = "1", Transports = [route] }, route);
    }

    [Fact]
    public async Task StartAsync_DoesNotWaitForADownTarget_AndRetriesUntilItCanBeRead()
    {
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                attempts++;
                if (attempts == 1)
                {
                    attempted.TrySetResult();
                    return Task.FromException<KaleidoRegistryTarget>(new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable, "down"));
                }

                recovered.TrySetResult();
                return Task.FromResult(Target());
            });
        var sut = CreateSut();

        await sut.StartAsync(TestContext.Current.CancellationToken);
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await time.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(1));
        Assert.Equal(1, attempts);
        time.Advance(TimeSpan.FromTicks(1));
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await sut.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task StopAsync_CancelsPendingRetry()
    {
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable, "down"));
        var sut = CreateSut();

        await sut.StartAsync(TestContext.Current.CancellationToken);
        await time.Waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await sut.StopAsync(TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(1));

        resolver.Verify(x => x.ResolveAsync("member", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed class TimerObservingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => waiting.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(1))
            {
                waiting.TrySetResult();
            }

            return timer;
        }
    }
}

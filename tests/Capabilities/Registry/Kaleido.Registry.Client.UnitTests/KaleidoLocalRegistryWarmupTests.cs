using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class KaleidoLocalRegistryWarmupTests : SutFixture
{
    private readonly Mock<IServiceScopeFactory> scopes = new();
    private readonly Mock<IServiceScope> scope = new();
    private readonly Mock<IServiceProvider> provider = new();
    private readonly Mock<IKaleidoRegistryTargetResolver> resolver = new();

    public KaleidoLocalRegistryWarmupTests()
    {
        provider.As<IKeyedServiceProvider>()
            .Setup(x => x.GetRequiredKeyedService(typeof(IKaleidoRegistryTargetResolver), "http"))
            .Returns(resolver.Object);
        scopes.Setup(x => x.CreateScope()).Returns(scope.Object);
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
    }

    private KaleidoLocalRegistryWarmup CreateSut(params KaleidoDirectTargetOptions[] targets) => new(scopes.Object, new KaleidoClientOptions
    {
        Targets = targets.Length == 0 ? [Target("member")] : targets,
    });

    private static KaleidoDirectTargetOptions Target(string name) => new()
    {
        ServiceName = name,
        ServiceVersion = "1",
        BaseUrl = $"https://{name}.test/",
    };

    private static KaleidoRegistryTarget RegistryTarget()
    {
        var id = new ServiceReference { Name = "member", Version = "1" };
        var registry = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition { Id = id, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported } }],
        };
        return new KaleidoRegistryTarget(registry, new RegistryServiceAvailability
        {
            Service = id,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        }, new Uri("https://member.test/"));
    }

    [Fact]
    public async Task StartAsync_WaitsForHttpCatalogBeforeCompleting()
    {
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readFinished = new TaskCompletionSource<KaleidoRegistryTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                readStarted.SetResult();
                return readFinished.Task;
            });
        var sut = CreateSut(Target("member"));

        var startup = sut.StartAsync(TestContext.Current.CancellationToken);
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(startup.IsCompleted);
        readFinished.SetResult(RegistryTarget());
        await startup;
        await sut.StopAsync(TestContext.Current.CancellationToken);
        resolver.Verify(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_FailedHttpReadFailsStartupWithoutRetry()
    {
        var failure = new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable, "down");
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        var sut = CreateSut();

        var actual = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => sut.StartAsync(TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        resolver.Verify(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_WarmsEveryHttpTarget()
    {
        resolver.Setup(x => x.ResolveAsync(It.IsAny<string>(), "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RegistryTarget());
        var sut = CreateSut(Target("member"), Target("other"));

        await sut.StartAsync(TestContext.Current.CancellationToken);

        resolver.Verify(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()), Times.Once);
        resolver.Verify(x => x.ResolveAsync("other", "1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_FailsIfAnyConfiguredCatalogCannotBeRead()
    {
        var failure = new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable, "down");
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RegistryTarget());
        resolver.Setup(x => x.ResolveAsync("other", "1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        var sut = CreateSut(Target("member"), Target("other"));

        Assert.Same(failure, await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => sut.StartAsync(TestContext.Current.CancellationToken)));
        resolver.Verify(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()), Times.Once);
        resolver.Verify(x => x.ResolveAsync("other", "1", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_LimitsConcurrentReads()
    {
        var eighthStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<KaleidoRegistryTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        resolver.Setup(x => x.ResolveAsync(It.IsAny<string>(), "1", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref started) == 8)
                {
                    eighthStarted.SetResult();
                }

                return release.Task;
            });
        var sut = CreateSut([.. Enumerable.Range(0, 9).Select(i => Target($"member{i}"))]);

        var startup = sut.StartAsync(TestContext.Current.CancellationToken);
        await eighthStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(8, Volatile.Read(ref started));
        Assert.False(startup.IsCompleted);
        release.SetResult(RegistryTarget());
        await startup;
        Assert.Equal(9, started);
    }

    [Fact]
    public async Task StartAsync_PropagatesCancellationToPendingReads()
    {
        using var cancellation = new CancellationTokenSource();
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<CancellationToken>()))
            .Returns(async (string _, string? _, CancellationToken token) =>
            {
                readStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return RegistryTarget();
            });
        var startup = CreateSut().StartAsync(cancellation.Token);
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup);
    }
}

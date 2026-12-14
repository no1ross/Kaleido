using Kaleido.Contracts.Registry.V1;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class KaleidoLocalRegistryGrpcWarmupTests : SutFixture
{
    private readonly Mock<IServiceScopeFactory> scopes = new();
    private readonly Mock<IServiceScope> scope = new();
    private readonly Mock<IServiceProvider> provider = new();
    private readonly Mock<IKaleidoRegistryTargetResolver> resolver = new();
    private readonly Mock<IServiceProviderIsKeyedService> keyedServices = new();

    public KaleidoLocalRegistryGrpcWarmupTests()
    {
        provider.As<IKeyedServiceProvider>()
            .Setup(x => x.GetRequiredKeyedService(typeof(IKaleidoRegistryTargetResolver), "grpc"))
            .Returns(resolver.Object);
        scopes.Setup(x => x.CreateScope()).Returns(scope.Object);
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
    }

    private KaleidoLocalRegistryGrpcWarmup CreateSut(params KaleidoDirectServiceTarget[] targets) =>
        new(scopes.Object, new KaleidoDirectTargets(targets), keyedServices.Object);

    private static KaleidoDirectServiceTarget Target(string name, string? transport = null) => new()
    {
        ServiceName = name,
        ServiceVersion = "1",
        BaseUrl = $"https://{name}.test/",
        Transport = transport,
    };

    private static KaleidoRegistryTarget RegistryTarget()
    {
        var id = new ServiceReference { Name = "member", Version = "1" };
        var transport = new TransportRouteDefinition { Transport = "grpc" };
        var route = new RouteDefinition { Service = id, Transports = [transport] };
        var registry = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition { Id = id, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported } }],
            Routing = [route],
        };
        return new KaleidoRegistryTarget(registry, new RegistryServiceAvailability
        {
            Service = id,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Routing = [route],
        }, transport);
    }

    [Fact]
    public async Task StartAsync_WaitsForAppOnlyGrpcRead()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource<KaleidoRegistryTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
        resolver.Setup(x => x.ResolveAsync("member", "1", It.Is<IReadOnlyCollection<string>>(values => values.Count == 1 && values.Contains("grpc")), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                started.SetResult();
                return finished.Task;
            });
        var sut = CreateSut(Target("member"));

        var startup = sut.StartAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(startup.IsCompleted);
        finished.SetResult(RegistryTarget());
        await startup;
        await sut.StopAsync(TestContext.Current.CancellationToken);
        resolver.Verify(x => x.ResolveAsync("member", "1", It.Is<IReadOnlyCollection<string>>(values => values.Count == 1 && values.Contains("grpc")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_FailedGrpcReadBlocksStartup()
    {
        var failure = new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable, "down");
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        var sut = CreateSut(Target("member", "grpc"));

        Assert.Same(failure, await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => sut.StartAsync(TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task StartAsync_SkipsHttpTargets()
    {
        keyedServices.Setup(x => x.IsKeyedService(typeof(IKaleidoRegistryTargetResolver), "http")).Returns(true);
        resolver.Setup(x => x.ResolveAsync("member", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RegistryTarget());
        var sut = CreateSut(Target("member", "GRPC"), Target("other", "http"));

        await sut.StartAsync(TestContext.Current.CancellationToken);

        resolver.Verify(x => x.ResolveAsync("member", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Once);
        resolver.Verify(x => x.ResolveAsync("other", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartAsync_RejectsHttpTargetWithoutHttpAdapter()
    {
        var sut = CreateSut(Target("member", "http"));

        var failure = await Assert.ThrowsAsync<KaleidoConfigurationException>(() => sut.StartAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        resolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task StartAsync_LimitsConcurrentReadsAndHonorsCancellation()
    {
        var eighth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<KaleidoRegistryTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        resolver.Setup(x => x.ResolveAsync(It.IsAny<string>(), "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref started) == 8)
                {
                    eighth.SetResult();
                }

                return release.Task;
            });
        var sut = CreateSut([.. Enumerable.Range(0, 9).Select(i => Target($"member{i}", "grpc"))]);
        using var cancellation = new CancellationTokenSource();

        var startup = sut.StartAsync(cancellation.Token);
        await eighth.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(8, Volatile.Read(ref started));
        cancellation.Cancel();
        release.SetResult(RegistryTarget());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup);
        Assert.Equal(8, started);
    }
}

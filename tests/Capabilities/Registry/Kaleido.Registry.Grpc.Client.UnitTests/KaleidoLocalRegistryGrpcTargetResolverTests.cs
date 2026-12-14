using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class KaleidoLocalRegistryGrpcTargetResolverTests : SutFixture
{
    private static KaleidoLocalRegistryGrpcTargetResolver CreateSut(KaleidoDirectTargets targets, KaleidoGrpcTargetCache cache,
        IKaleidoTransportSelector selector) => new(targets, selector,
        new RegistryGrpcChannelFactory(_ => throw new InvalidOperationException("No network call was expected.")), cache,
        Mock.Of<IKaleidoGrpcResilience>());

    [Fact]
    public async Task ResolveAsync_RejectsAnUnconfiguredServiceBeforeUsingTheNetwork()
    {
        using var services = new ServiceCollection().AddSingleton<KaleidoGrpcTargetCache>().BuildServiceProvider();
        var selector = new Mock<IKaleidoTransportSelector>();
        var sut = CreateSut(new KaleidoDirectTargets([]), services.GetRequiredService<KaleidoGrpcTargetCache>(), selector.Object);

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            sut.ResolveAsync("clinic", "1", ["grpc"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        selector.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResolveAsync_RejectsAnHttpTargetBeforeCreatingAChannel()
    {
        using var cache = new KaleidoGrpcTargetCache();
        var selector = new Mock<IKaleidoTransportSelector>();
        var targets = new KaleidoDirectTargets([new KaleidoDirectServiceTarget
        {
            ServiceName = "clinic", ServiceVersion = "1", BaseUrl = "https://clinic.internal/", Transport = "http",
        }]);
        var sut = CreateSut(targets, cache, selector.Object);

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            sut.ResolveAsync("clinic", "1", ["grpc"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Empty(cache.Entries);
        selector.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResolveAsync_RejectsAClientRegisteredForHttpOrBothProtocols()
    {
        using var services = new ServiceCollection().AddSingleton<KaleidoGrpcTargetCache>().BuildServiceProvider();
        var sut = CreateSut(new KaleidoDirectTargets([]), services.GetRequiredService<KaleidoGrpcTargetCache>(), Mock.Of<IKaleidoTransportSelector>());

        await Assert.ThrowsAsync<KaleidoConfigurationException>(() => sut.ResolveAsync("clinic", "1", ["http"], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<KaleidoConfigurationException>(() => sut.ResolveAsync("clinic", "1", ["grpc", "http"], TestContext.Current.CancellationToken));
    }
}

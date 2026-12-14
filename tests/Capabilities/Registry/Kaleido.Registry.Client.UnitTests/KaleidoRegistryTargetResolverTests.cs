using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class KaleidoRegistryTargetResolverTests : Kaleido.UnitTests.SutFixture
{
    private static readonly RegistryContractDescriptor Contract = new() { Name = "kaleido-registry", Version = "1.0" };
    private static readonly RegistrySnapshot Snapshot = new() { GeneratedAt = DateTimeOffset.UnixEpoch };
    private static readonly AvailabilityDefinition Available = new() { Status = "available" };
    private static readonly ServiceReference OldService = new() { Name = "clinic", Version = "1" };
    private static readonly ServiceReference CurrentService = new() { Name = "clinic", Version = "2" };
    private readonly Mock<IKaleidoRegistrySource> source = new();
    private readonly RegistryDocument registry = new()
    {
        Contract = Contract,
        Snapshot = Snapshot,
        Diagnostics = new RegistryDiagnostics(),
        Services =
        [
            new ServiceDefinition { Id = OldService, Availability = Available },
            new ServiceDefinition { Id = CurrentService, Availability = Available },
        ],
    };

    public KaleidoRegistryTargetResolverTests()
    {
        source.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryAvailabilityDocument
        {
            Contract = Contract,
            Snapshot = Snapshot,
            AvailabilityIntervalMilliseconds = 1000,
            Services =
            [
                new RegistryServiceAvailability { Service = OldService, Availability = Available },
                new RegistryServiceAvailability { Service = CurrentService, Availability = Available, IsCurrent = true },
            ],
        });
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(registry);
    }

    private KaleidoRegistryTargetResolver CreateSut() => new(source.Object);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutAnExplicitVersion_SelectsTheCurrentService()
    {
        var target = await CreateSut().ResolveAsync("CLINIC", serviceVersion: null, Cancel);

        Assert.Same(registry, target.Registry);
        Assert.Equal("2", target.Service.Service.Version);
        Assert.Null(target.Origin);
    }

    [Fact]
    public async Task AnExplicitVersion_StaysOnThatVersion()
    {
        var target = await CreateSut().ResolveAsync("clinic", "1", Cancel);

        Assert.Equal("1", target.Service.Service.Version);
    }

    [Fact]
    public async Task AnExplicitVersion_DoesNotMatchAnotherVersionByCase()
    {
        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("clinic", "ONE", Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
        source.Verify(x => x.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnUnknownService_DoesNotInventATarget()
    {
        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("missing", null, Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
        source.Verify(x => x.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AvailabilityWithoutPublishedService_DoesNotBecomeATarget()
    {
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(registry with { Services = [registry.Services[0]] });

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("clinic", null, Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }
}

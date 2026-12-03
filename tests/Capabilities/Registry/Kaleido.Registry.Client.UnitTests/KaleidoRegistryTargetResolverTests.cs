using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class KaleidoRegistryTargetResolverTests : Kaleido.UnitTests.SutFixture
{
    private static readonly RegistryContractDescriptor Contract = new() { Name = "kaleido-registry", Version = "1.0" };
    private static readonly RegistrySnapshot Snapshot = new() { GeneratedAt = DateTimeOffset.UnixEpoch };
    private static readonly AvailabilityDefinition Available = new() { Status = "available" };
    private static readonly TransportRouteDefinition OldRoute = new() { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/clinic/1" } };
    private static readonly TransportRouteDefinition CurrentRoute = new() { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/clinic/2" } };
    private static readonly ServiceReference OldService = new() { Name = "clinic", Version = "1" };
    private static readonly ServiceReference CurrentService = new() { Name = "clinic", Version = "2" };
    private readonly Mock<IKaleidoRegistrySource> source = new();
    private readonly Mock<IKaleidoTransportSelector> selector = new();
    private readonly RegistryDocument registry = new() { Contract = Contract, Snapshot = Snapshot, Diagnostics = new RegistryDiagnostics() };

    public KaleidoRegistryTargetResolverTests()
    {
        source.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryAvailabilityDocument
        {
            Contract = Contract,
            Snapshot = Snapshot,
            AvailabilityIntervalMilliseconds = 1000,
            Services =
            [
                new RegistryServiceAvailability { Service = OldService, Availability = Available, Routing = [new RouteDefinition { Service = OldService, Transports = [OldRoute] }] },
                new RegistryServiceAvailability { Service = CurrentService, Availability = Available, IsCurrent = true, Routing = [new RouteDefinition { Service = CurrentService, Transports = [CurrentRoute] }] },
            ],
        });
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(registry);
        selector.Setup(x => x.Select(It.IsAny<IReadOnlyCollection<TransportRouteDefinition>>(), It.IsAny<IReadOnlyCollection<string>>()))
            .Returns((IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> _) => Assert.Single(routes));
    }

    private KaleidoRegistryTargetResolver CreateSut() => new(source.Object, selector.Object);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutAnExplicitVersion_SelectsTheCurrentService()
    {
        var target = await CreateSut().ResolveAsync("CLINIC", serviceVersion: null, ["http"], Cancel);

        Assert.Same(registry, target.Registry);
        Assert.Equal("2", target.Service.Service.Version);
        Assert.Same(CurrentRoute, target.Transport);
        Assert.Null(target.Origin);
    }

    [Fact]
    public async Task AnExplicitVersion_StaysOnThatVersion()
    {
        var target = await CreateSut().ResolveAsync("clinic", "1", ["http"], Cancel);

        Assert.Equal("1", target.Service.Service.Version);
        Assert.Same(OldRoute, target.Transport);
    }

    [Fact]
    public async Task AnExplicitVersion_DoesNotMatchAnotherVersionByCase()
    {
        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("clinic", "ONE", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
        selector.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnUnknownService_DoesNotInventARoute()
    {
        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("missing", null, ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
        selector.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WithoutASupportedTransport_DoesNotInventOne()
    {
        selector.Setup(x => x.Select(It.IsAny<IReadOnlyCollection<TransportRouteDefinition>>(), It.IsAny<IReadOnlyCollection<string>>()))
            .Returns((TransportRouteDefinition?)null);

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("clinic", null, ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
        source.Verify(x => x.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RouteForAnotherVersion_DoesNotBecomeTheSelectedServiceRoute()
    {
        source.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryAvailabilityDocument
        {
            Contract = Contract,
            Snapshot = Snapshot,
            AvailabilityIntervalMilliseconds = 1000,
            Services = [new RegistryServiceAvailability
            {
                Service = CurrentService,
                Availability = Available,
                IsCurrent = true,
                Routing = [new RouteDefinition { Service = OldService, Transports = [OldRoute] }],
            }],
        });
        selector.Setup(x => x.Select(It.IsAny<IReadOnlyCollection<TransportRouteDefinition>>(), It.IsAny<IReadOnlyCollection<string>>()))
            .Returns((IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> _) => routes.FirstOrDefault());

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("clinic", null, ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
        source.Verify(x => x.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}

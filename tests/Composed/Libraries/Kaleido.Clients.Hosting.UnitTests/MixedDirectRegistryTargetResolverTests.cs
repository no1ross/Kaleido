using Kaleido.Contracts.Registry.V1;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Registry.Client;

namespace Kaleido.Clients.Hosting.UnitTests;

public sealed class MixedDirectRegistryTargetResolverTests : SutFixture
{
    private readonly Mock<IKaleidoRegistryTargetResolver> http = new();
    private readonly Mock<IKaleidoRegistryTargetResolver> grpc = new();
    private static readonly ServiceReference Service = new() { Name = "clinic", Version = "1" };
    private static readonly Uri Origin = new("https://clinic.internal/");

    private MixedDirectRegistryTargetResolver CreateSut(string? transport) => new(
        new KaleidoDirectTargets([new KaleidoDirectServiceTarget
        {
            ServiceName = Service.Name, ServiceVersion = Service.Version, BaseUrl = Origin.AbsoluteUri, Transport = transport,
        }]), http.Object, grpc.Object);

    private static KaleidoRegistryTarget Response(string transport)
    {
        var route = new TransportRouteDefinition
        {
            Transport = transport,
            Http = transport == "http" ? new HttpRouteDefinition { BasePath = "/" } : null,
        };
        var routing = new RouteDefinition { Service = Service, Transports = [route] };
        return new KaleidoRegistryTarget(new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = "kaleido-registry", Version = "1.0" },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch },
            Diagnostics = new RegistryDiagnostics(),
            Routing = [routing],
        }, new RegistryServiceAvailability
        {
            Service = Service,
            Availability = new AvailabilityDefinition { Status = "notReported" },
            Routing = [routing],
        }, route, Origin);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("grpc")]
    public async Task UsesOnlyTheConfiguredTransportForRegistryAndCapabilityRouting(string transport)
    {
        var selected = transport == "http" ? http : grpc;
        selected.Setup(x => x.ResolveAsync("clinic", "1", It.Is<IReadOnlyCollection<string>>(values =>
            values.Count == 1 && values.Contains(transport)), It.IsAny<CancellationToken>())).ReturnsAsync(Response(transport));

        var result = await CreateSut(transport).ResolveAsync("clinic", "1", [transport], TestContext.Current.CancellationToken);

        Assert.Equal(transport, result.Transport.Transport);
        (transport == "http" ? grpc : http).VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnconfiguredTargetFailsBeforeAnyNetwork()
    {
        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut("grpc")
            .ResolveAsync("unknown", "1", ["grpc"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        http.VerifyNoOtherCalls();
        grpc.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MismatchedClientTransportFailsBeforeAnyNetwork()
    {
        var error = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut("grpc")
            .ResolveAsync("clinic", "1", ["http"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, error.Code);
        http.VerifyNoOtherCalls();
        grpc.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MissingTransportCannotSelectAReader()
    {
        var error = await Assert.ThrowsAsync<KaleidoConfigurationException>(() => CreateSut(null)
            .ResolveAsync("clinic", "1", ["http"], TestContext.Current.CancellationToken));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
        http.VerifyNoOtherCalls();
        grpc.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task FailedConfiguredReaderNeverAttemptsAnotherTransport()
    {
        grpc.Setup(x => x.ResolveAsync("clinic", "1", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable, "unreachable"));

        await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut("grpc")
            .ResolveAsync("clinic", "1", ["grpc"], TestContext.Current.CancellationToken));
        http.VerifyNoOtherCalls();
    }
}

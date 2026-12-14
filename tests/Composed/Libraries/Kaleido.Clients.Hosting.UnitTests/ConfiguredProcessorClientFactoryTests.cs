using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Process.Client;
using Kaleido.Registry.Client;

namespace Kaleido.Clients.Hosting.UnitTests;

public sealed class ConfiguredProcessorClientFactoryTests : SutFixture
{
    private readonly Mock<IKaleidoProcessorClientFactory> http = new();
    private readonly Mock<IKaleidoProcessorClientFactory> grpc = new();
    private readonly Mock<IKaleidoProcessorClient> httpClient = new();
    private readonly Mock<IKaleidoProcessorClient> grpcClient = new();

    private ConfiguredProcessorClientFactory CreateSut(string? clinicTransport = "grpc") => new(new KaleidoDirectTargets(
    [
        new KaleidoDirectServiceTarget { ServiceName = "orders", ServiceVersion = "1", BaseUrl = "https://orders.internal/", Transport = "http" },
        new KaleidoDirectServiceTarget { ServiceName = "clinic", ServiceVersion = "2", BaseUrl = "https://clinic.internal/", Transport = clinicTransport },
    ]), http.Object, grpc.Object);

    [Fact]
    public void GetClient_SelectsOnlyTheConfiguredAdapterAndPinsEachVersion()
    {
        http.Setup(x => x.GetClient("orders", "1")).Returns(httpClient.Object);
        grpc.Setup(x => x.GetClient("clinic", "2")).Returns(grpcClient.Object);
        var sut = CreateSut();

        Assert.Same(httpClient.Object, sut.GetClient("orders", "1"));
        Assert.Same(grpcClient.Object, sut.GetClient("clinic", "2"));
        Assert.Same(grpcClient.Object, sut.GetClient("clinic"));
        http.Verify(x => x.GetClient("orders", "1"), Times.Once);
        grpc.Verify(x => x.GetClient("clinic", "2"), Times.Exactly(2));
    }

    [Fact]
    public void GetClient_WithoutConfiguredTransportFailsRatherThanSelectingHttp()
    {
        var sut = CreateSut(clinicTransport: null);

        Assert.Throws<KaleidoConfigurationException>(() => sut.GetClient("clinic", "2"));
        grpc.VerifyNoOtherCalls();
        http.VerifyNoOtherCalls();
    }

    [Fact]
    public void GetClient_UnknownOrUnpinnedVersionFailsBeforeCreatingAClient()
    {
        var sut = CreateSut();

        Assert.Throws<KaleidoRegistryClientException>(() => sut.GetClient("unknown", "1"));
        Assert.Throws<KaleidoRegistryClientException>(() => sut.GetClient("orders", "2"));
        grpc.VerifyNoOtherCalls();
        http.VerifyNoOtherCalls();
    }
}

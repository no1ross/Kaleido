using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;

namespace Kaleido.Clients.Hosting.UnitTests;

public sealed class ConfiguredQueryableClientFactoryTests : SutFixture
{
    private readonly Mock<IKaleidoQueryableClientFactory> http = new();
    private readonly Mock<IKaleidoQueryableClientFactory> grpc = new();
    private readonly Mock<IKaleidoQueryableClient> httpClient = new();
    private readonly Mock<IKaleidoQueryableClient> grpcClient = new();

    private ConfiguredQueryableClientFactory CreateSut(string? clinicTransport = "grpc") => new(new KaleidoDirectTargets(
    [
        new KaleidoDirectServiceTarget { ServiceName = "orders", ServiceVersion = "1", BaseUrl = "https://orders.internal/", Transport = "http" },
        new KaleidoDirectServiceTarget { ServiceName = "clinic", ServiceVersion = "2", BaseUrl = "https://clinic.internal/", Transport = clinicTransport },
    ]), http.Object, grpc.Object);

    [Fact]
    public void GetClient_UsesTheSameConfiguredTransportAsProcess()
    {
        http.Setup(x => x.GetClient("orders", "1")).Returns(httpClient.Object);
        grpc.Setup(x => x.GetClient("clinic", "2")).Returns(grpcClient.Object);
        var sut = CreateSut();

        Assert.Same(httpClient.Object, sut.GetClient("orders", "1"));
        Assert.Same(grpcClient.Object, sut.GetClient("clinic", "2"));
        grpc.Verify(x => x.GetClient("clinic", "2"), Times.Once);
        http.Verify(x => x.GetClient("orders", "1"), Times.Once);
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
    public void GetClient_UnknownServiceFailsWithoutInstantiatingAProtocolClient()
    {
        Assert.Throws<KaleidoRegistryClientException>(() => CreateSut().GetClient("unknown"));
        http.VerifyNoOtherCalls();
        grpc.VerifyNoOtherCalls();
    }
}

using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;

namespace Kaleido.Process.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcProcessorClientFactoryTests : SutFixture
{
    private static KaleidoGrpcProcessorClientFactory CreateSut() => new(
        Mock.Of<IKaleidoRegistryTargetResolver>(),
        new ProcessGrpcChannelFactory(Gateway: null),
        Mock.Of<IKaleidoGrpcChannelPool>(),
        Mock.Of<IKaleidoGrpcResilience>(),
        Mock.Of<IKaleidoGrpcCredentialStamper>(),
        Mock.Of<IProcessV1ProtoMapper>(),
        Mock.Of<IKaleidoCorrelationContextAccessor>(),
        Mock.Of<IKaleidoGrpcCorrelation>(),
        new KaleidoServiceOptions { ServiceName = "consumer", ServiceVersion = "1" });

    [Fact]
    public void GetClient_RejectsMissingIdentityAndPinsAnExplicitVersion()
    {
        var sut = CreateSut();
        Assert.IsType<KaleidoGrpcProcessorClient>(sut.GetClient("clinic", "1"));
        Assert.IsType<KaleidoGrpcProcessorClient>(sut.GetClient("clinic"));
        Assert.Throws<ArgumentException>(() => sut.GetClient("", "1"));
        Assert.Throws<ArgumentException>(() => sut.GetClient("clinic", ""));
    }
}

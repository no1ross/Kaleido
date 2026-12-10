using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;

namespace Kaleido.Queryable.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcQueryableClientFactoryTests : SutFixture
{
    private static KaleidoGrpcQueryableClientFactory CreateSut() => new(
        Mock.Of<IKaleidoRegistryTargetResolver>(),
        new QueryableGrpcChannelFactory(Gateway: null),
        Mock.Of<IKaleidoGrpcChannelPool>(),
        Mock.Of<IKaleidoGrpcResilience>(),
        Mock.Of<IKaleidoGrpcCredentialStamper>(),
        Mock.Of<IQueryableGrpcWireMapper>(),
        Mock.Of<IKaleidoCorrelationContextAccessor>(),
        Mock.Of<IKaleidoGrpcCorrelation>(),
        new KaleidoServiceOptions { ServiceName = "consumer", ServiceVersion = "1" });

    [Fact]
    public void GetClient_RequiresAServiceAndPinsExplicitVersions()
    {
        var sut = CreateSut();
        Assert.IsType<KaleidoGrpcQueryableClient>(sut.GetClient("clinic", "1"));
        Assert.IsType<KaleidoGrpcQueryableClient>(sut.GetClient("clinic"));
        Assert.Throws<ArgumentException>(() => sut.GetClient("", "1"));
        Assert.Throws<ArgumentException>(() => sut.GetClient("clinic", ""));
    }
}

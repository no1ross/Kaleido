using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Grpc.UnitTests;

public sealed class GrpcCorrelationServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddGrpcCorrelation_RegistersOneScopedMapperWithoutAHostWideInterceptor()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddGrpcCorrelation());
        builder.Object.AddGrpcCorrelation();

        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoGrpcCorrelation)
            && entry.ImplementationType == typeof(KaleidoGrpcCorrelation)
            && entry.Lifetime == ServiceLifetime.Scoped);
    }
}

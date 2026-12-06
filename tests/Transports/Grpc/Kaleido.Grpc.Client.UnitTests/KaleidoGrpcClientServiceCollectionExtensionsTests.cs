using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcClientServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddGrpcClientCredentials_RequiresAnExplicitHostProvider()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(builder.Object.AddGrpcClientCredentials);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void AddGrpcClientCredentials_RegistersTheSharedStamperOnce()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddGrpcClientCredentials());
        builder.Object.AddGrpcClientCredentials();

        Assert.Single(services, service => service.ServiceType == typeof(IKaleidoGrpcCredentialStamper)
            && service.ImplementationType == typeof(KaleidoGrpcCredentialStamper));
    }
}

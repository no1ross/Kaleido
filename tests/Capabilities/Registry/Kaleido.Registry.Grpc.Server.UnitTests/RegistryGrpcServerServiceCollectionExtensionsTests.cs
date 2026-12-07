using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class RegistryGrpcServerServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddLocalRegistryGrpcServer_RegistersARealReaderAndPolicyOnce()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddLocalRegistryGrpcServer("registry-reader"));
        builder.Object.AddLocalRegistryGrpcServer("registry-reader");

        Assert.Equal("registry-reader", Assert.Single(services, service => service.ServiceType == typeof(RegistryGrpcReaderPolicy))
            .ImplementationInstance is RegistryGrpcReaderPolicy reader ? reader.Name : null);
        Assert.Single(services, service => service.ServiceType.Name == "IRegistryV1ProtoMapper");
        Assert.Single(services, service => service.ServiceType.Name == "IKaleidoLocalRegistrySnapshot");
    }

    [Fact]
    public void AddLocalRegistryGrpcServer_RejectsMissingReaderPolicy()
    {
        var builder = new Mock<IKaleidoBuilder>();
        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddLocalRegistryGrpcServer(" "));
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void AddLocalRegistryGrpcDiscovery_RequiresExplicitServerAuthorization()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(builder.Object.AddLocalRegistryGrpcDiscovery);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IRegistryCallerAccessEvaluator));
    }

    [Fact]
    public void AddLocalRegistryGrpcServer_RejectsNullBuilder() =>
        Assert.Throws<ArgumentNullException>(() => RegistryGrpcServerServiceCollectionExtensions.AddLocalRegistryGrpcServer(null!, "reader"));
}

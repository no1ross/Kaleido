using Kaleido.Exceptions;
using Kaleido.Registry.Server;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class RegistryControlGrpcServerServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddCentralRegistryGrpcServer_RequiresTheNeutralAuthority()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(builder.Object.AddCentralRegistryGrpcServer);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void AddCentralRegistryGrpcServer_RegistersTheActualValidatorAndMapper()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new KaleidoRegistryOptions());
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddCentralRegistryGrpcServer());
        builder.Object.AddCentralRegistryGrpcServer();

        Assert.Single(services, service => service.ImplementationType == typeof(GrpcRegistryPublicationValidator));
        Assert.Single(services, service => service.ServiceType.Name == "IRegistryV1ProtoMapper");
    }
}

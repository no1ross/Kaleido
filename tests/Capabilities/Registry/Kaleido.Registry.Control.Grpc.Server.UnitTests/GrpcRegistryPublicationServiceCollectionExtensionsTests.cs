using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class GrpcRegistryPublicationServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddGrpcRegistryPublicationValidation_RegistersTheValidatorOnce()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        builder.Object.AddGrpcRegistryPublicationValidation().AddGrpcRegistryPublicationValidation();

        var registration = Assert.Single(services, service => service.ImplementationType == typeof(GrpcRegistryPublicationValidator));
        Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);
        Assert.Equal("IRegistryTransportPublicationValidator", registration.ServiceType.Name);
    }

    [Fact]
    public void AddGrpcRegistryPublicationValidation_RejectsANullBuilder() =>
        Assert.Throws<ArgumentNullException>(() => GrpcRegistryPublicationServiceCollectionExtensions.AddGrpcRegistryPublicationValidation(null!));
}

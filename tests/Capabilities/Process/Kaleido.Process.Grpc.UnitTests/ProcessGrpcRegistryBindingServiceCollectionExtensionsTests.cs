using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.UnitTests;

public sealed class ProcessGrpcRegistryBindingServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddProcessGrpcBindings_RegistersTheContributorOnce()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        builder.Object.AddProcessGrpcBindings().AddProcessGrpcBindings();

        var registration = Assert.Single(services, service => service.ImplementationType == typeof(ProcessGrpcRegistryBindingContributor));
        Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);
        Assert.Equal("IProcessV1BindingContributor", registration.ServiceType.Name);
    }

    [Fact]
    public void AddProcessGrpcBindings_RejectsANullBuilder() =>
        Assert.Throws<ArgumentNullException>(() => ProcessGrpcRegistryBindingServiceCollectionExtensions.AddProcessGrpcBindings(null!));
}

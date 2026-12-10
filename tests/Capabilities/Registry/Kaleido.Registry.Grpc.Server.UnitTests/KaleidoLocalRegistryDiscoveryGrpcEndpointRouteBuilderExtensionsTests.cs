using Kaleido.Exceptions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class KaleidoLocalRegistryDiscoveryGrpcEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public void MapKaleidoLocalRegistryDiscoveryGrpc_RequiresExplicitFilteredRegistration()
    {
        using var services = new ServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoLocalRegistryDiscoveryGrpc);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void MapKaleidoLocalRegistryDiscoveryGrpc_RejectsAProviderWithoutRegistrationInspection()
    {
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(Mock.Of<IServiceProvider>());

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoLocalRegistryDiscoveryGrpc);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MapKaleidoLocalRegistryDiscoveryGrpc_RequiresBothSnapshotAndCallerEvaluator(bool registerSnapshot)
    {
        var registrations = new ServiceCollection();
        if (registerSnapshot)
        {
            registrations.AddSingleton(Mock.Of<IKaleidoLocalRegistrySnapshot>());
        }
        else
        {
            registrations.AddSingleton(Mock.Of<IRegistryCallerAccessEvaluator>());
        }

        using var services = registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoLocalRegistryDiscoveryGrpc);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }
}

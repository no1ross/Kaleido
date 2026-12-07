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
}

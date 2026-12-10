using Kaleido.Exceptions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class KaleidoLocalRegistryGrpcEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public void MapKaleidoLocalRegistryGrpc_RequiresReaderRegistration()
    {
        var endpoints = new Mock<IEndpointRouteBuilder>();
        using var services = new ServiceCollection().BuildServiceProvider();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoLocalRegistryGrpc);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void MapKaleidoLocalRegistryGrpc_RejectsAProviderWithoutRegistrationInspection()
    {
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(Mock.Of<IServiceProvider>());

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoLocalRegistryGrpc);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void MapKaleidoLocalRegistryGrpc_RejectsNullBuilder() =>
        Assert.Throws<ArgumentNullException>(() => KaleidoLocalRegistryGrpcEndpointRouteBuilderExtensions.MapKaleidoLocalRegistryGrpc(null!));
}

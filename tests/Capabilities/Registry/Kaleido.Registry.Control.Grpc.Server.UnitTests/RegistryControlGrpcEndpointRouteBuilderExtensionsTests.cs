using Kaleido.Exceptions;
using Kaleido.Registry.Grpc;
using Kaleido.Registry.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class RegistryControlGrpcEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public void MapKaleidoControlRegistryGrpc_RequiresAnAuthorityAndStore()
    {
        var endpoints = new Mock<IEndpointRouteBuilder>();
        using var empty = new ServiceCollection().BuildServiceProvider();
        endpoints.Setup(x => x.ServiceProvider).Returns(empty);

        var missing = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoControlRegistryGrpc);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, missing.Code);

        using var withoutGrpc = new ServiceCollection().AddSingleton(Mock.Of<IControlRegistry>()).BuildServiceProvider();
        endpoints.Setup(x => x.ServiceProvider).Returns(withoutGrpc);
        var missingGrpc = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoControlRegistryGrpc);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, missingGrpc.Code);

        using var withoutStore = new ServiceCollection()
            .AddSingleton(Mock.Of<IControlRegistry>())
            .AddSingleton(Mock.Of<IRegistryV1ProtoMapper>())
            .BuildServiceProvider();
        endpoints.Setup(x => x.ServiceProvider).Returns(withoutStore);
        var missingStore = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoControlRegistryGrpc);
        Assert.Equal(ConfigurationErrorCodes.StoresNotChosen, missingStore.Code);

        using var withoutAuthority = new ServiceCollection()
            .AddSingleton(Mock.Of<IRegistryV1ProtoMapper>())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        endpoints.Setup(x => x.ServiceProvider).Returns(withoutAuthority);
        var missingAuthority = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoControlRegistryGrpc);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, missingAuthority.Code);
    }
}

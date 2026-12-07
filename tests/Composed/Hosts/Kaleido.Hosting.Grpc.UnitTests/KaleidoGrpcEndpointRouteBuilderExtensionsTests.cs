using Kaleido.Exceptions;
using Kaleido.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.Grpc.UnitTests;

public sealed class KaleidoGrpcEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public void MapKaleidoGrpc_RequiresAHostAuthenticationSchemeWhenEnforcingAccess()
    {
        var configured = new ServiceCollection();
        configured.AddSingleton(new KaleidoGrpcHostingSelection(process: true, queryable: false));
        configured.AddSingleton(new KaleidoServerOptions { AuthorizationMode = KaleidoAuthorizationMode.Authenticated });
        using var services = configured.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoGrpc);

        Assert.Equal(ConfigurationErrorCodes.AuthenticationNotConfigured, failure.Code);
    }

    [Fact]
    public void MapKaleidoGrpc_RefusesToPretendAnUnregisteredHostHasGrpcEndpoints()
    {
        using var services = new ServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapKaleidoGrpc);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }
}

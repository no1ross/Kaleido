using Kaleido.Exceptions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public void MapProcessGrpc_RequiresTheRealRuntimeAndExplicitStores()
    {
        using var services = new ServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapProcessGrpc);

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration, failure.Code);
    }
}

using Kaleido.Exceptions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Server.UnitTests;

public sealed class QueryableGrpcEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public void MapQueryableGrpc_DoesNotMapAnUnregisteredRuntime()
    {
        using var services = new ServiceCollection().BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapQueryableGrpc);

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, failure.Code);
    }
}

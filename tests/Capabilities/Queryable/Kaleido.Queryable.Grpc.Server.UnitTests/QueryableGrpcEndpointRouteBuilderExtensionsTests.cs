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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MapQueryableGrpc_RequiresBothTheRuntimeAndGrpcMapper(bool registerRuntime)
    {
        var registrations = new ServiceCollection();
        if (registerRuntime)
        {
            registrations.AddSingleton(Mock.Of<IQueryableService>());
        }
        else
        {
            registrations.AddSingleton(Mock.Of<IQueryableGrpcRequestMapper>());
        }

        using var services = registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapQueryableGrpc);

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, failure.Code);
    }
}

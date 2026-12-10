using Kaleido.Exceptions;
using Kaleido.Process.Storage;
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

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    public void MapProcessGrpc_RejectsEachMissingRegistration(bool runtime, bool mapper, bool contextStore, bool idempotencyStore)
    {
        var registrations = new ServiceCollection();
        if (runtime)
        {
            registrations.AddSingleton(Mock.Of<IProcessorRuntime>());
        }

        if (mapper)
        {
            registrations.AddSingleton(Mock.Of<IProcessV1ProtoMapper>());
        }

        if (contextStore)
        {
            registrations.AddSingleton(Mock.Of<IProcessContextStore>());
        }

        if (idempotencyStore)
        {
            registrations.AddSingleton(Mock.Of<IProcessIdempotencyStore>());
        }
        using var services = registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var endpoints = new Mock<IEndpointRouteBuilder>();
        endpoints.Setup(x => x.ServiceProvider).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(endpoints.Object.MapProcessGrpc);

        Assert.Equal(runtime && mapper ? ConfigurationErrorCodes.StoresNotChosen : ProcessorErrorCodes.InvalidRegistration,
            failure.Code);
    }
}

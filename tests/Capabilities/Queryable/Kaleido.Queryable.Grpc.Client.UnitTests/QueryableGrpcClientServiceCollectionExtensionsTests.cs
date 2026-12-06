using Grpc.Net.Client;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Client.UnitTests;

public sealed class QueryableGrpcClientServiceCollectionExtensionsTests : SutFixture
{
    private static Mock<IKaleidoBuilder> Builder(IServiceCollection services)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().Build());
        return builder;
    }

    [Fact]
    public void AddQueryableGrpcClients_RequiresTheGrpcRegistryRegistration()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());

        var failure = Assert.Throws<KaleidoConfigurationException>(() =>
            Builder(services).Object.AddQueryableGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IKaleidoQueryableClientFactory));
    }

    [Fact]
    public void AddQueryableGrpcClients_InstallsOneGrpcFactoryAndRejectsDuplicates()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = Builder(services);

        Assert.Same(builder.Object, builder.Object.AddQueryableGrpcClients(GrpcChannel.ForAddress));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoQueryableClientFactory)
            && entry.ImplementationType == typeof(KaleidoGrpcQueryableClientFactory));
        Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddQueryableGrpcClients(GrpcChannel.ForAddress));
    }
}

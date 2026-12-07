using Grpc.Net.Client;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Client.UnitTests;

public sealed class ProcessGrpcClientServiceCollectionExtensionsTests : SutFixture
{
    private static Mock<IKaleidoBuilder> Builder(IServiceCollection services)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().Build());
        return builder;
    }

    [Fact]
    public void AddProcessGrpcClients_RequiresAnExplicitGrpcRegistryResolver()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services).Object
            .AddProcessGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void AddProcessGrpcClients_RejectsAmbiguousTransportRegistrations()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = Builder(services);

        Assert.Same(builder.Object, builder.Object.AddProcessGrpcClients(GrpcChannel.ForAddress));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoProcessorClientFactory)
            && entry.ImplementationType == typeof(KaleidoGrpcProcessorClientFactory));
        Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddProcessGrpcClients(GrpcChannel.ForAddress));
    }
}

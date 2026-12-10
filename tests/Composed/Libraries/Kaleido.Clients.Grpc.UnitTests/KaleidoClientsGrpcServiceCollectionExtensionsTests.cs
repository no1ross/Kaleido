using Grpc.Net.Client;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Clients.Grpc.UnitTests;

public sealed class KaleidoClientsGrpcServiceCollectionExtensionsTests : SutFixture
{
    private static Mock<IKaleidoBuilder> Builder(IServiceCollection services, bool direct = false)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        var config = direct
            ? new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kaleido:Targets:0:ServiceName"] = "clinic",
                ["Kaleido:Targets:0:ServiceVersion"] = "1",
                ["Kaleido:Targets:0:BaseUrl"] = "https://clinic.internal/",
            }).Build()
            : new ConfigurationBuilder().Build();
        builder.Setup(x => x.Configuration).Returns(config);
        return builder;
    }

    [Fact]
    public void AddGrpcClients_DirectRegistersSeparateResolverAndBothCapabilityFactoriesOnce()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = Builder(services, direct: true);

        Assert.Same(builder.Object, builder.Object.AddGrpcClients(GrpcChannel.ForAddress, GrpcChannel.ForAddress));

        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoRegistryTargetResolver));
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(ICentralRegistrySource));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoProcessorClientFactory));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoQueryableClientFactory));
        Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddGrpcClients(GrpcChannel.ForAddress, GrpcChannel.ForAddress));
    }

    [Fact]
    public void AddGrpcClients_RequiresCredentialsBeforeRegisteringTheDirectResolver()
    {
        var services = new ServiceCollection();

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, direct: true).Object
            .AddGrpcClients(GrpcChannel.ForAddress, GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void AddGrpcClients_RejectsAnExistingHttpCapabilityFactoryWithoutChangingRegistrySelection()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Mock.Of<IKaleidoProcessorClientFactory>());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, direct: true).Object
            .AddGrpcClients(GrpcChannel.ForAddress, GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IKaleidoRegistryTargetResolver));
    }

    [Fact]
    public void AddGrpcClients_DirectRejectsAPreviouslySelectedRegistryResolverBeforeAddingFactories()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        services.AddScoped(_ => Mock.Of<IKaleidoRegistryTargetResolver>());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, direct: true).Object
            .AddGrpcClients(GrpcChannel.ForAddress, GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IKaleidoProcessorClientFactory)
            || entry.ServiceType == typeof(IKaleidoQueryableClientFactory));
    }

    [Fact]
    public void AddGrpcClients_SingleFactoryRequiresAnExistingGrpcRegistryResolver()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = Builder(services);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddGrpcClients(GrpcChannel.ForAddress)).Code);
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());

        Assert.Same(builder.Object, builder.Object.AddGrpcClients(GrpcChannel.ForAddress));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoProcessorClientFactory));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoQueryableClientFactory));
    }
}

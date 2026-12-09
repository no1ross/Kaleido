using Grpc.Net.Client;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Client.UnitTests;

public sealed class QueryableGrpcClientServiceCollectionExtensionsTests : SutFixture
{
    private static Mock<IKaleidoBuilder> Builder(IServiceCollection services, string? gateway = null)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = gateway }).Build());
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

    [Theory]
    [InlineData("not-an-origin")]
    [InlineData("ftp://gateway.internal/")]
    [InlineData("https://user:password@gateway.internal/")]
    [InlineData("https://gateway.internal/path")]
    [InlineData("https://gateway.internal/?query=1")]
    [InlineData("https://gateway.internal/#fragment")]
    public void AddQueryableGrpcClients_RejectsUnsafeGatewayOrigins(string origin)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, origin).Object
            .AddQueryableGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain(services, service => service.ServiceType == typeof(IKaleidoQueryableClientFactory));
    }

    [Fact]
    public void AddQueryableGrpcClients_RejectsGatewayWithDirectTargets()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());
        services.AddSingleton(new KaleidoDirectTargets([]));

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, "https://gateway.internal/").Object
            .AddQueryableGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void AddQueryableGrpcClients_UsesValidGatewayOrigin()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());

        Builder(services, "https://gateway.internal/").Object.AddQueryableGrpcClients(GrpcChannel.ForAddress);

        var factory = Assert.IsType<QueryableGrpcChannelFactory>(Assert.Single(services,
            service => service.ServiceType == typeof(QueryableGrpcChannelFactory)).ImplementationInstance);
        Assert.Equal("https://gateway.internal/", factory.Gateway?.AbsoluteUri);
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

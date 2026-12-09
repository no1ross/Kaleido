using Grpc.Net.Client;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Client.UnitTests;

public sealed class ProcessGrpcClientServiceCollectionExtensionsTests : SutFixture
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
    public void AddProcessGrpcClients_RequiresAnExplicitGrpcRegistryResolver()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services).Object
            .AddProcessGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Theory]
    [InlineData("not-an-origin")]
    [InlineData("ftp://gateway.internal/")]
    [InlineData("https://user:password@gateway.internal/")]
    [InlineData("https://gateway.internal/path")]
    [InlineData("https://gateway.internal/?query=1")]
    [InlineData("https://gateway.internal/#fragment")]
    public void AddProcessGrpcClients_RejectsUnsafeGatewayOrigins(string origin)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, origin).Object
            .AddProcessGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain(services, service => service.ServiceType == typeof(IKaleidoProcessorClientFactory));
    }

    [Fact]
    public void AddProcessGrpcClients_RejectsGatewayWithDirectTargets()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());
        services.AddSingleton(new KaleidoDirectTargets([]));

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services, "https://gateway.internal/").Object
            .AddProcessGrpcClients(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void AddProcessGrpcClients_UsesValidGatewayOrigin()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddSingleton(new RegistryGrpcClientTransportMarker());
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());

        Builder(services, "https://gateway.internal/").Object.AddProcessGrpcClients(GrpcChannel.ForAddress);

        var factory = Assert.IsType<ProcessGrpcChannelFactory>(Assert.Single(services,
            service => service.ServiceType == typeof(ProcessGrpcChannelFactory)).ImplementationInstance);
        Assert.Equal("https://gateway.internal/", factory.Gateway?.AbsoluteUri);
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

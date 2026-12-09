using Grpc.Net.Client;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class RegistryGrpcCentralClientServiceCollectionExtensionsTests : SutFixture
{
    private static Mock<IKaleidoBuilder> Builder(IServiceCollection services, string? url)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Kaleido:BaseUrl"] = url }).Build());
        return builder;
    }

    [Fact]
    public void AddRegistryGrpcClient_RequiresHostCredentialsAndATrustedOrigin()
    {
        var services = new ServiceCollection();
        var builder = Builder(services, "https://control.internal/");
        Func<Uri, GrpcChannel> channels = GrpcChannel.ForAddress;

        var missing = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddRegistryGrpcClient(channels));
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, missing.Code);
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        builder = Builder(services, "https://user:secret@control.internal/path");
        Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddRegistryGrpcClient(channels));
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IKaleidoRegistryClient));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ftp://control.internal/")]
    [InlineData("https://control.internal/?q=1")]
    [InlineData("https://control.internal/#fragment")]
    public void AddRegistryGrpcClient_RejectsUntrustedOriginsWithoutRegisteringClient(string? url)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = Builder(services, url);

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddRegistryGrpcClient(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IKaleidoRegistryClient));
    }

    [Fact]
    public void AddRegistryGrpcParticipation_RejectsDirectResolverBeforeAddingCentralServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoRegistryTargetResolver>());
        var builder = Builder(services, "https://control.internal/");

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddRegistryGrpcParticipation(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IKaleidoRegistryClient));
    }

    [Fact]
    public void AddRegistryGrpcClient_RegistersOnlyTheGrpcTransportWithoutParticipation()
    {
        var services = new ServiceCollection();
        using var unrelated = GrpcChannel.ForAddress("https://other.internal/");
        services.AddSingleton(unrelated);
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = Builder(services, "https://control.internal/");
        Func<Uri, GrpcChannel> channels = GrpcChannel.ForAddress;

        Assert.Same(builder.Object, builder.Object.AddRegistryGrpcClient(channels));

        Assert.Single(services, entry => entry.ImplementationType == typeof(KaleidoGrpcRegistryClient));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoGrpcResilience));
        Assert.Equal(new Uri("https://control.internal/"), Assert.IsType<RegistryGrpcGatewayOrigin>(Assert.Single(services,
            entry => entry.ServiceType == typeof(RegistryGrpcGatewayOrigin)).ImplementationInstance).Origin);
        Assert.Single(services, entry => entry.ServiceType == typeof(GrpcChannel) && entry.IsKeyedService
            && string.Equals(entry.ServiceKey as string, RegistryGrpcClientNames.ChannelKey, StringComparison.Ordinal));
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(ICentralRegistrySource));
        var duplicate = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddRegistryGrpcClient(channels));
        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, duplicate.Code);
    }
}

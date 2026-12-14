using Grpc.Net.Client;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class RegistryGrpcClientServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddLocalRegistryGrpcClient_BindsOnlyApprovedTargetsAndGrpcResolver()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "https://clinic.internal/",
        }).Build());
        Func<Uri, GrpcChannel> channel = GrpcChannel.ForAddress;

        Assert.Same(builder.Object, builder.Object.AddLocalRegistryGrpcClient(channel));

        var targets = Assert.IsType<KaleidoDirectTargets>(Assert.Single(services, entry => entry.ServiceType == typeof(KaleidoDirectTargets)).ImplementationInstance);
        Assert.Equal("1", targets.Find("clinic", "1")?.ServiceVersion);
        Assert.Single(services, entry => entry.ServiceType.Name == "IKaleidoRegistryTargetResolver" && entry.ServiceKey is null);
        Assert.Single(services, entry => entry.ServiceType.Name == "IKaleidoRegistryTargetResolver" && Equals(entry.ServiceKey, "grpc"));
        Assert.Single(services, entry => entry.ServiceType == typeof(IKaleidoGrpcResilience));
        Assert.Single(services, entry => entry.ServiceType == typeof(IHostedService)
            && entry.ImplementationType == typeof(KaleidoLocalRegistryGrpcWarmup));
        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddLocalRegistryGrpcClient(channel));
        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
    }

    [Fact]
    public void AddLocalRegistryGrpcClient_WithoutTargetsInstallsNoopWarmup()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().Build());

        builder.Object.AddLocalRegistryGrpcClient(GrpcChannel.ForAddress);

        Assert.Single(services, entry => entry.ServiceType == typeof(IHostedService)
            && entry.ImplementationType == typeof(KaleidoLocalRegistryGrpcWarmup));
    }

    [Fact]
    public void AddLocalRegistryGrpcClient_RejectsCentralDiscoveryRegisteredWithoutADirectResolver()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<ICentralRegistrySource>());
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddLocalRegistryGrpcClient(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ImplementationType == typeof(KaleidoLocalRegistryGrpcWarmup));
    }

    [Fact]
    public void AddLocalRegistryGrpcClient_RejectsTooManyConfiguredTargetsBeforeRegistration()
    {
        var services = new ServiceCollection();
        var entries = Enumerable.Range(0, 129).ToDictionary(index => $"Kaleido:Targets:{index}:ServiceName",
            _ => (string?)"clinic");
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(entries).Build());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddLocalRegistryGrpcClient(GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain(services, service => service.ServiceType.Name == "IKaleidoRegistryTargetResolver");
    }

    [Fact]
    public void AddLocalRegistryGrpcClient_RejectsAnUnsafeConfiguredOrigin()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "https://user:secret@clinic.internal/path",
        }).Build());

        Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddLocalRegistryGrpcClient(uri => GrpcChannel.ForAddress(uri)));
        Assert.DoesNotContain(services, entry => entry.ServiceType.Name == "IKaleidoRegistryTargetResolver");
    }
}

using Kaleido.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Configuration;

namespace Kaleido.Registry.Router.UnitTests;

public sealed class KaleidoRegistryRouterServiceCollectionExtensionsTests : SutFixture
{
    private static IKaleidoBuilder Builder() => new ServiceCollection().AddKaleido(new ConfigurationBuilder().Build(), new()
    {
        ServiceName = "registry",
        ServiceVersion = "1",
        Assemblies = [typeof(KaleidoRegistryRouterServiceCollectionExtensionsTests).Assembly],
        TypeFilter = _ => false,
    });

    [Fact]
    public void AddCentralRegistryRouter_AddsOneAuthorityAndOptionalRouterWithoutParticipant()
    {
        var builder = Builder().AddCentralRegistryRouter(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });

        Assert.Single(builder.Services, service => service.ServiceType == typeof(IProxyConfigProvider));
        Assert.Single(builder.Services, service => service.ServiceType == typeof(RegistryRouterProxyConfigProvider));
        Assert.Single(builder.Services, service => service.ServiceType == typeof(Kaleido.Registry.Server.IRegistryHealthExpectations));
        Assert.Equal(2, builder.Services.Count(service => service.ServiceType == typeof(IHostedService)
            && service.ImplementationFactory is not null));
        Assert.Contains(builder.Services, service => service.ServiceType.Name == "StoreRegistrySource");
        Assert.DoesNotContain(builder.Services, service => service.ServiceType.Name == "CentralRegistrySync");
    }

    [Fact]
    public void AddCentralRegistryRouter_RejectsDuplicateCompositionWithoutAnotherLifecycle()
    {
        var builder = Builder().AddCentralRegistryRouter(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration,
            Assert.Throws<KaleidoConfigurationException>(() => builder.AddCentralRegistryRouter()).Code);
        Assert.Single(builder.Services, service => service.ServiceType == typeof(IProxyConfigProvider));
        Assert.Single(builder.Services, service => service.ServiceType == typeof(RegistryRouterProxyConfigProvider));
        Assert.Single(builder.Services, service => service.ServiceType == typeof(Kaleido.Registry.Server.IRegistryHealthExpectations));
    }

    [Fact]
    public void AddCentralRegistryRouter_CopiesCodeSuppliedTargetsBeforeRegistration()
    {
        var targets = new List<KaleidoRegistryRouterTargetOptions>
        {
            new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://catalog.test/" },
        };
        var builder = Builder().AddCentralRegistryRouter(new KaleidoRegistryRouterOptions { Targets = targets },
            serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });
        targets.Clear();

        var options = Assert.IsType<KaleidoRegistryRouterOptions>(builder.Services.Single(service =>
            service.ServiceType == typeof(KaleidoRegistryRouterOptions)).ImplementationInstance);
        Assert.Single(options.Targets);
    }

    [Fact]
    public void AddCentralRegistryRouter_InvalidOptionsFailBeforeInstallingAnAuthority()
    {
        var builder = Builder();
        var invalid = new KaleidoRegistryRouterOptions
        {
            Targets = [new()
            {
                ServiceName = "catalog",
                ServiceVersion = "1",
                BaseUrl = "https://user:secret@catalog.test/",
            }],
        };

        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddCentralRegistryRouter(invalid));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
        Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(Kaleido.Registry.Server.KaleidoRegistryOptions));
    }
}

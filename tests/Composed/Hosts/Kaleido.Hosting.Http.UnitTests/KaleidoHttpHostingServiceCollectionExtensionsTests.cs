using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.Http.UnitTests;

public sealed class KaleidoHttpHostingServiceCollectionExtensionsTests : SutFixture
{
    private static IKaleidoBuilder Builder()
    {
        var services = new ServiceCollection();
        return services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(KaleidoHttpHostingServiceCollectionExtensionsTests).Assembly],
            TypeFilter = _ => false,
        });
    }

    [Fact]
    public void AddHttpHosting_RegistersLocalRegistryWithoutCentralAuthority()
    {
        var builder = Builder().AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } });

        Assert.Contains(builder.Services, x => x.ServiceType == typeof(KaleidoHttpServerOptions));
        Assert.Contains(builder.Services, x => x.ServiceType == typeof(Kaleido.Registry.Http.Server.IKaleidoRegistryService));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(Kaleido.Registry.Server.KaleidoRegistryOptions));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IProcessorRuntime));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IQueryableService));
    }

    [Fact]
    public void AddCentralRegistryHttpHosting_RegistersAuthorityButNoLocalCapabilityRuntime()
    {
        var builder = Builder().AddCentralRegistryHttpHosting(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });

        Assert.Contains(builder.Services, x => x.ServiceType == typeof(Kaleido.Registry.Server.KaleidoRegistryOptions));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IProcessorRuntime));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IQueryableService));
    }

    [Fact]
    public void AddHttpHosting_RejectsDuplicateComposition()
    {
        var builder = Builder().AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } });

        Assert.Throws<KaleidoConfigurationException>(() => builder.AddHttpHosting());
    }
}

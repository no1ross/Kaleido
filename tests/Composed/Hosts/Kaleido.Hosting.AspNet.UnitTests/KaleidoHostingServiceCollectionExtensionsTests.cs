using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.AspNet.UnitTests;

public sealed class KaleidoHostingServiceCollectionExtensionsTests : SutFixture
{
    private static IKaleidoBuilder Builder()
    {
        var services = new ServiceCollection();
        return services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(KaleidoHostingServiceCollectionExtensionsTests).Assembly],
            TypeFilter = _ => false,
        });
    }

    [Fact]
    public void AddHosting_RegistersLocalRegistryWithoutCentralAuthority()
    {
        var builder = Builder().AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } });

        Assert.Contains(builder.Services, x => x.ServiceType == typeof(KaleidoHttpServerOptions));
        Assert.Contains(builder.Services, x => x.ServiceType.Name == "KaleidoLocalRegistrySource");
        Assert.DoesNotContain(builder.Services, x => x.ServiceType.Name == "KaleidoRegistryOptions");
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IProcessorRuntime));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IQueryableService));
    }

    [Fact]
    public void AddHosting_RejectsDuplicateComposition()
    {
        var builder = Builder().AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } });

        Assert.Throws<KaleidoConfigurationException>(() => builder.AddHosting());
    }

    [Fact]
    public void AddHosting_RejectsAnExistingCentralAuthorityRole()
    {
        var builder = Builder().AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });

        Assert.Throws<KaleidoConfigurationException>(() => builder.AddHosting());
    }
}

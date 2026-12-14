using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Hosting.UnitTests;

public sealed class CentralRegistryHostingServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void AddCentralRegistry_RegistersConfiguredAuthorityButNoLocalCapabilityRuntime()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(CentralRegistryHostingServiceCollectionExtensionsTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistry(new KaleidoRegistryOptions { RegistrantPolicy = "app-registrant", ReaderPolicy = "app-reader" },
            serverOptions: new() { AuthorizationMode = Kaleido.Server.KaleidoAuthorizationMode.None });

        var options = Assert.IsType<KaleidoRegistryOptions>(Assert.Single(builder.Services, x => x.ServiceType == typeof(KaleidoRegistryOptions)).ImplementationInstance);
        Assert.Equal("app-registrant", options.RegistrantPolicy);
        Assert.Equal("app-reader", options.ReaderPolicy);
        Assert.Contains(builder.Services, x => x.ServiceType == typeof(Action<Microsoft.AspNetCore.Routing.IEndpointRouteBuilder>)
            && Equals(x.ServiceKey, "Kaleido.CentralRegistry"));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(Kaleido.Process.IProcessorRuntime));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(Kaleido.Queryable.IQueryableService));
    }
}

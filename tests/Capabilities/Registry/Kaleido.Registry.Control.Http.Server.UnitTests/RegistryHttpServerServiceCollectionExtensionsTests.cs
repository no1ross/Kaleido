using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Control.Http.Server.UnitTests;

public sealed class RegistryHttpServerServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void AddCentralRegistryHttpHosting_RegistersAuthorityButNoLocalCapabilityRuntime()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(RegistryHttpServerServiceCollectionExtensionsTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistryHttpHosting(serverOptions: new() { AuthorizationMode = Kaleido.Server.KaleidoAuthorizationMode.None });

        Assert.Contains(builder.Services, x => x.ServiceType == typeof(KaleidoRegistryOptions));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(Kaleido.Process.IProcessorRuntime));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(Kaleido.Queryable.IQueryableService));
    }
}

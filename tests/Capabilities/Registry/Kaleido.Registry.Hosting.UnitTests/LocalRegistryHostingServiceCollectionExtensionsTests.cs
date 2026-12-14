using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Hosting.UnitTests;

public sealed class LocalRegistryHostingServiceCollectionExtensionsTests : SutFixture
{
    private static IKaleidoBuilder Builder(IReadOnlyDictionary<string, string?>? values = null) =>
        new ServiceCollection().AddKaleido(new ConfigurationBuilder().AddInMemoryCollection(values ?? new Dictionary<string, string?>()).Build(), new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(LocalRegistryHostingServiceCollectionExtensionsTests).Assembly],
        });

    [Fact]
    public void LocalReaderPolicy_ConfigOverridesCodeValue()
    {
        var builder = Builder(new Dictionary<string, string?> { ["Kaleido:Registry:LocalReaderPolicy"] = "configured-reader" });
        builder.AddLocalRegistryHttpServer("code-reader");

        Assert.Equal("configured-reader", Assert.Single(builder.Services, x => x.ServiceType == typeof(KaleidoLocalRegistryReaderPolicy))
            .ImplementationInstance is KaleidoLocalRegistryReaderPolicy policy ? policy.Name : null);
    }

    [Fact]
    public void LocalHttpServer_RegistersItsLocalReaderOnce()
    {
        var builder = Builder();
        builder.AddLocalRegistryHttpServer().AddLocalRegistryHttpServer();

        Assert.Single(builder.Services, service => service.ServiceType == typeof(KaleidoLocalRegistrySource));
    }

    [Fact]
    public void BlankLocalReaderPolicy_RejectsConfiguration()
    {
        var builder = Builder(new Dictionary<string, string?> { ["Kaleido:Registry:LocalReaderPolicy"] = " " });

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.AddLocalRegistryHttpServer());

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }
}

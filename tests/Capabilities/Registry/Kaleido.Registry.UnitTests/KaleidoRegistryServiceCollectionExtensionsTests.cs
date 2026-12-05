using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.UnitTests;

public sealed class KaleidoRegistryServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void AddLocalRegistry_WhenBuilderIsNull_Throws()
    {
        IKaleidoBuilder? builder = null;

        Assert.Throws<ArgumentNullException>(() => builder!.AddLocalRegistry());
    }

    [Fact]
    public void AddLocalRegistry_RegistersSeparateLocalDefinitionsRoutesAndValidator()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.SetupGet(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddLocalRegistry());
        builder.Object.AddLocalRegistry();

        Assert.Single(services, x => x.ServiceType == typeof(IRegistryV1DefinitionValidator) && x.ImplementationType == typeof(RegistryV1DefinitionValidator));
        Assert.Single(services, x => x.ServiceType == typeof(IRegistryV1ValueEvaluator) && x.ImplementationType == typeof(RegistryV1ValueEvaluator));
        Assert.Single(services, x => x.ServiceType == typeof(IRegistryV1ValueProjector) && x.ImplementationType == typeof(RegistryV1ValueProjector));
        Assert.Single(services, x => x.ServiceType == typeof(IRegistryV1DefinitionSource) && x.ImplementationType == typeof(KaleidoLocalRegistry));
        Assert.Single(services, x => x.ServiceType == typeof(IRegistryV1RouteSource) && x.ImplementationType == typeof(KaleidoLocalRegistryRoutes));
        Assert.Single(services, x => x.ServiceType == typeof(IKaleidoLocalRegistrySnapshot) && x.ImplementationType == typeof(KaleidoLocalRegistrySnapshot));
        Assert.Single(services, x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(KaleidoLocalRegistryStartup));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IKaleidoV1LocalCapabilities));
    }
}

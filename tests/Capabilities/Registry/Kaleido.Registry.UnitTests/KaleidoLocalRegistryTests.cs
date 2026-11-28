namespace Kaleido.Registry.UnitTests;

public sealed class KaleidoLocalRegistryTests : Kaleido.UnitTests.SutFixture
{
    private static KaleidoLocalRegistry CreateSut(
        IEnumerable<IKaleidoLocalCapabilities>? capabilities = null,
        IEnumerable<IProcessRegistryBindingContributor>? processBindings = null,
        IEnumerable<IQueryableRegistryBindingContributor>? queryableBindings = null) =>
        new(capabilities ?? [], processBindings ?? [], queryableBindings ?? [],
            new KaleidoServiceOptions { ServiceName = "member", ServiceVersion = "2" });

    [Fact]
    public void WithNoCapabilities_ReturnsAnEmptyLocalCatalog()
    {
        var catalog = CreateSut().Capabilities();

        Assert.Empty(catalog.Processes);
        Assert.Empty(catalog.Queryables);
        Assert.Empty(catalog.Routes);
    }

    [Theory]
    [InlineData("other", "2")]
    [InlineData("member", "3")]
    public void AForeignServiceOrVersion_CannotAppearInTheLocalCatalog(string name, string version)
    {
        var local = new Mock<IKaleidoLocalCapabilities>();
        local.Setup(x => x.Capabilities()).Returns(new KaleidoRegistry
        {
            Processes = [new ProcessRegistryItem { Name = "Review", ServiceName = name, ServiceVersion = version }],
        });

        Assert.Throws<Kaleido.Exceptions.KaleidoConfigurationException>(() => CreateSut([local.Object]));
    }

    [Fact]
    public void Capabilities_IncludesOnlyLocalContributionsAndAppliesTransportBindings()
    {
        var process = new ProcessRegistryItem { Name = "Review", ServiceName = "member", ServiceVersion = "2" };
        var query = new QueryableRegistryItem { Name = "Members", ServiceName = "member", ServiceVersion = "2" };
        var local = new Mock<IKaleidoLocalCapabilities>();
        local.Setup(x => x.Capabilities()).Returns(new KaleidoRegistry
        {
            Processes = [process],
            Queryables = [query],
        });
        var processBinding = new Mock<IProcessRegistryBindingContributor>();
        processBinding.Setup(x => x.Bind(process, It.IsAny<KaleidoServiceOptions>())).Returns(process);
        var queryBinding = new Mock<IQueryableRegistryBindingContributor>();
        queryBinding.Setup(x => x.Bind(query, It.IsAny<KaleidoServiceOptions>())).Returns(query);

        var catalog = CreateSut([local.Object], [processBinding.Object], [queryBinding.Object]).Capabilities();

        Assert.Same(process, Assert.Single(catalog.Processes));
        Assert.Same(query, Assert.Single(catalog.Queryables));
        processBinding.Verify(x => x.Bind(process, It.Is<KaleidoServiceOptions>(service => service.ServiceVersion == "2")), Times.Once);
        queryBinding.Verify(x => x.Bind(query, It.Is<KaleidoServiceOptions>(service => service.ServiceName == "member")), Times.Once);
    }
}

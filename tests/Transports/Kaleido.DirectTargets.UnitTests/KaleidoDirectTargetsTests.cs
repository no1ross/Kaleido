using Kaleido.Exceptions;

namespace Kaleido.DirectTargets.UnitTests;

public sealed class KaleidoDirectTargetsTests : SutFixture
{
    private static KaleidoDirectTargets CreateSut(IEnumerable<KaleidoDirectServiceTarget> targets) => new(targets);

    private static KaleidoDirectServiceTarget Target(string name = "clinic", string version = "1", string origin = "https://clinic.internal/") => new()
    {
        ServiceName = name,
        ServiceVersion = version,
        BaseUrl = origin,
    };

    [Fact]
    public void Find_PinsTheVersionWithoutClaimingServerProtocolSupport()
    {
        var source = Target();
        var sut = CreateSut([source, Target(version: "2")]);

        var selected = Assert.IsType<KaleidoDirectServiceTarget>(sut.Find("CLINIC", "1"));
        Assert.Equal("https://clinic.internal/", selected.BaseUrl);
        Assert.Null(selected.Transport);
        Assert.Null(sut.Find("clinic", serviceVersion: null));
        Assert.Null(sut.Find("clinic", "3"));
        Assert.Same(selected, sut.Find("clinic", "1"));
        Assert.NotSame(source, selected);
        Assert.DoesNotContain(typeof(KaleidoDirectServiceTarget).GetProperties(), property => string.Equals(property.Name, "Transports", StringComparison.Ordinal));
    }

    [Fact]
    public void Find_UsesTheSoleConfiguredVersionWithoutInventingADestination()
    {
        var sut = CreateSut([Target()]);

        Assert.Equal("1", sut.Find("clinic", null)?.ServiceVersion);
        Assert.Null(sut.Find("other", null));
        Assert.Equal("https://clinic.internal/", sut.Find("clinic", "1")?.BaseUrl);
    }

    [Theory]
    [InlineData("http", "http")]
    [InlineData("GRPC", "grpc")]
    public void Find_KeepsAnExplicitRegistryBootstrapTransport(string configured, string expected)
    {
        var selected = Assert.IsType<KaleidoDirectServiceTarget>(CreateSut([Target() with { Transport = configured }]).Find("clinic", "1"));

        Assert.Equal(expected, selected.Transport);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("")]
    [InlineData("http,grpc")]
    public void Constructor_RejectsUnknownRegistryBootstrapTransport(string value)
    {
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut([Target() with { Transport = value }]));
    }

    [Theory]
    [InlineData("https://user:secret@clinic.internal/")]
    [InlineData("https://clinic.internal/path")]
    [InlineData("https://clinic.internal/?x=1")]
    [InlineData("https://clinic.internal/#fragment")]
    [InlineData("not-a-url")]
    public void Constructor_RejectsUnsafeOrigins(string origin)
    {
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut([Target(origin: origin)]));
    }

    [Fact]
    public void Constructor_RejectsDuplicateOrInvalidServiceVersions()
    {
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut([Target(), Target(name: "CLINIC")]));
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut([Target(name: "Invalid")]));
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut([Target(version: " ")]));
    }
}

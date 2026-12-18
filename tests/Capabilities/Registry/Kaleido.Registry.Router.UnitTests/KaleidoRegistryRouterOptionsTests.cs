using Kaleido.Transport.Contracts;

namespace Kaleido.Registry.Router.UnitTests;

public sealed class KaleidoRegistryRouterOptionsTests : SutFixture<KaleidoRegistryRouterOptions>
{
    protected override KaleidoRegistryRouterOptions CreateSut() => new();

    [Theory]
    [InlineData("ftp://service.test/", "1")]
    [InlineData("https://user:secret@service.test/", "1")]
    [InlineData("https://service.test/path", "1")]
    [InlineData("https://service.test/?query=1", "1")]
    [InlineData("https://service.test/", "bad/version")]
    public void Validate_RejectsUnsafeTargetWithoutEchoingItsValue(string origin, string version)
    {
        var options = Sut with
        {
            Targets = [new() { ServiceName = "catalog", ServiceVersion = version, BaseUrl = origin }],
        };

        var error = Assert.Throws<KaleidoConfigurationException>(() => KaleidoRegistryRouterOptions.Validate(options));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
        Assert.DoesNotContain(origin, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_DefaultRejectsLoopbackHttpVip()
    {
        var options = Sut with { Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "http://localhost/" }] };
        KaleidoRegistryRouterOptions.Validate(options);
        var error = Assert.Throws<KaleidoConfigurationException>(() => KaleidoRegistryRouterOptions.ValidateTransport(options, KaleidoHttpTransport.RequireHttps));
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
        Assert.DoesNotContain("http://localhost", error.Message, StringComparison.Ordinal);
        KaleidoRegistryRouterOptions.ValidateTransport(options, KaleidoHttpTransport.SecuredByPlatform);
    }

    [Fact]
    public void ValidateTransport_RejectsMalformedDestinationEvenWhenCalledDirectly()
    {
        var options = Sut with { Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "not-an-origin" }] };

        var error = Assert.Throws<KaleidoConfigurationException>(() =>
            KaleidoRegistryRouterOptions.ValidateTransport(options, KaleidoHttpTransport.RequireHttps));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

    [Fact]
    public void ValidateTransport_RejectsUnknownPolicy()
    {
        var error = Assert.Throws<KaleidoConfigurationException>(() =>
            KaleidoRegistryRouterOptions.ValidateTransport(Sut, (KaleidoHttpTransport)99));

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public void Validate_RejectsAmbiguousServiceVersions()
    {
        var options = Sut with
        {
            Targets = [
                new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://first.test/" },
                new() { ServiceName = "CATALOG", ServiceVersion = "1", BaseUrl = "https://second.test/" },
            ],
        };

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => KaleidoRegistryRouterOptions.Validate(options)).Code);
    }

    [Fact]
    public void Validate_RejectsNonPositiveRefreshInterval()
    {
        var options = Sut with { RefreshInterval = TimeSpan.Zero };

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => KaleidoRegistryRouterOptions.Validate(options)).Code);
    }

    [Fact]
    public void Snapshot_DoesNotRetainAMutableTargetCollection()
    {
        var targets = new List<KaleidoRegistryRouterTargetOptions>
        {
            new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://first.test/" },
        };
        var options = Sut with { Targets = targets };

        var snapshot = options.Snapshot();
        targets.Clear();

        Assert.Single(snapshot.Targets);
    }
}

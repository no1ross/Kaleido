namespace Kaleido.Transport.Client.Configuration.UnitTests;

public sealed class KaleidoClientOptionsTests
    : Kaleido.UnitTests.SutFixture<KaleidoClientOptions>
{
    protected override KaleidoClientOptions CreateSut() => new();

    private static KaleidoDirectTargetOptions Target(string service = "member", string version = "1", string origin = "https://member.test/") => new()
    {
        ServiceName = service,
        ServiceVersion = version,
        BaseUrl = origin,
    };

    [Fact]
    public void Validate_TheDefaults_Pass()
    {
        KaleidoClientOptions.Validate(Sut);

        Assert.Null(Sut.BaseUrl);
    }

    // Nothing is adjusted: an out-of-range shared setting stops startup, naming the setting.
    [Fact]
    public void Validate_AnInvalidResilienceValue_FailsWithItsCode()
    {
        var options = Sut with { Resilience = Sut.Resilience with { RetryDelay = TimeSpan.Zero } };

        var exception = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, exception.Code);
        Assert.StartsWith("Kaleido:Client:Resilience:RetryDelay", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_AConfiguredGatewayAndDirectTargets_RejectsTheAmbiguousMode()
    {
        var options = Sut with { BaseUrl = "https://gateway.test/", Targets = [Target()] };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, failure.Code);
    }

    [Theory]
    [InlineData("ftp://member.test/")]
    [InlineData("https://member.test/registry")]
    [InlineData("https://member.test/?next=other")]
    [InlineData("https://member.test/#fragment")]
    [InlineData("https://user:secret@member.test/")]
    public void Validate_UnsafeDirectOrigin_IsRejectedWithoutEchoingCredentials(string origin)
    {
        var options = Sut with { Targets = [Target(origin: origin)] };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, failure.Code);
        Assert.DoesNotContain("secret", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_DuplicateTargetIdentity_IsRejected()
    {
        var options = Sut with { Targets = [Target(), Target(origin: "https://other.test/")] };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, failure.Code);
    }

    [Theory]
    [InlineData("member!", "1")]
    [InlineData("member", "-1")]
    public void Validate_InvalidTargetIdentity_IsRejected(string service, string version)
    {
        var options = Sut with { Targets = [Target(service: service, version: version)] };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, failure.Code);
    }

    [Fact]
    public void Validate_NullTargetEntry_IsRejected()
    {
        var options = Sut with { Targets = [null!] };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, failure.Code);
    }

    [Fact]
    public void Validate_NullTargetCollection_IsRejected()
    {
        var options = Sut with { Targets = null! };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => KaleidoClientOptions.Validate(options));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, failure.Code);
    }

    [Fact]
    public void Snapshot_ClonesCodeSuppliedTargets()
    {
        var originals = new List<KaleidoDirectTargetOptions> { Target() };
        var options = Sut with { Targets = originals };

        var snapshot = options.Snapshot();
        originals[0] = Target(service: "orders");

        Assert.Equal("member", Assert.Single(snapshot.Targets).ServiceName);
        Assert.NotSame(options.Targets, snapshot.Targets);
    }
}

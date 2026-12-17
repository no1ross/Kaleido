namespace Kaleido.Transport.Client.Resilience.UnitTests;

public sealed class KaleidoResilienceOptionsTests
    : Kaleido.UnitTests.SutFixture<KaleidoResilienceOptions>
{
    protected override KaleidoResilienceOptions CreateSut() => new();

    [Fact]
    public void Defaults_AreOn_WithConservativeSettings()
    {
        var options = Sut;

        Assert.True(options.Enabled);
        Assert.Equal(3, options.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(10), options.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), options.TotalTimeout);
    }

    [Fact]
    public void InterfaceValidation_UsesTheConfiguredResilienceSection()
    {
        IKaleidoOptions options = Sut with { TotalTimeout = TimeSpan.Zero };

        Assert.Equal("Kaleido:Client:Resilience", options.ConfigurationPath);
        var exception = Assert.Throws<KaleidoConfigurationException>(options.Validate);
        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, exception.Code);
        Assert.Contains("Kaleido:Client:Resilience:TotalTimeout", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ANonPositiveClientTimeout_IsAConfigurationError()
    {
        var options = Sut with { TotalTimeout = TimeSpan.Zero };

        var exception = Assert.Throws<KaleidoConfigurationException>(() => KaleidoResilienceOptions.Validate(options, "Kaleido:Client:Resilience"));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, exception.Code);
    }

    [Fact]
    public void Validate_TheSharedRules_ApplyWithTheClientsCode()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(
            () => KaleidoResilienceOptions.Validate(Sut with { MaxRetryAttempts = -1 }, "Kaleido:Client:Resilience"));

        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, exception.Code);
        Assert.Equal("Kaleido:Client:Resilience:MaxRetryAttempts must not be negative.", exception.Message);
    }
}

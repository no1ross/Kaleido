using Kaleido.Exceptions;

namespace Kaleido.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcResilienceOptionsTests : SutFixture<KaleidoGrpcResilienceOptions>
{
    protected override KaleidoGrpcResilienceOptions CreateSut() => new();

    [Fact]
    public void DefaultsAndPathAreBounded()
    {
        Assert.Equal("Kaleido:Grpc:Resilience", ((IKaleidoOptions)Sut).ConfigurationPath);
        Assert.True(Sut.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), Sut.TotalTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), Sut.AttemptTimeout);
        Assert.Equal(3, Sut.MaxRetryAttempts);
        ((IKaleidoOptions)Sut).Validate();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RejectsNonpositiveTotalTimeout(int seconds)
    {
        var options = Sut with { TotalTimeout = TimeSpan.FromSeconds(seconds) };
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => ((IKaleidoOptions)options).Validate()).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void RejectsInvalidSettings(int setting)
    {
        var options = setting switch
        {
            0 => Sut with { AttemptTimeout = TimeSpan.Zero },
            1 => Sut with { MaxRetryAttempts = -1 },
            2 => Sut with { RetryDelay = TimeSpan.Zero },
            3 => Sut with { CircuitBreakerFailureRatio = 1.5 },
            4 => Sut with { CircuitBreakerMinimumThroughput = 1 },
            5 => Sut with { CircuitBreakerSamplingDuration = TimeSpan.Zero },
            6 => Sut with { CircuitBreakerBreakDuration = TimeSpan.Zero },
            _ => Sut with { MaxRetryDelay = TimeSpan.Zero },
        };
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => ((IKaleidoOptions)options).Validate()).Code);
    }
}

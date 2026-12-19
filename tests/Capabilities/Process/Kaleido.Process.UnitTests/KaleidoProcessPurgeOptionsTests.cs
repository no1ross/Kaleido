using System.Globalization;
using Kaleido.Exceptions;
using Kaleido.UnitTests;

namespace Kaleido.Process.UnitTests;

public sealed class KaleidoProcessPurgeOptionsTests : SutFixture<KaleidoProcessPurgeOptions>
{
    protected override KaleidoProcessPurgeOptions CreateSut() => new();

    [Fact]
    public void Defaults_AreBoundedAndDoNotSelectOtherVersions()
    {
        Assert.Equal(TimeSpan.FromDays(90), Sut.Retention);
        Assert.Equal(TimeSpan.FromDays(1), Sut.Interval);
        Assert.Equal((500, 20), (Sut.BatchSize, Sut.MaxBatchesPerRun));
        Assert.Empty(Sut.RetiredVersions);
        Assert.Equal("Kaleido:Process:Purge", ((IKaleidoOptions)Sut).ConfigurationPath);
        ((IKaleidoOptions)Sut).Validate();
    }

    [Theory]
    [InlineData("retention")]
    [InlineData("interval")]
    [InlineData("retention-too-long")]
    [InlineData("interval-too-long")]
    [InlineData("batch")]
    [InlineData("budget")]
    [InlineData("duplicate")]
    [InlineData("invalid-version")]
    [InlineData("too-many-versions")]
    [InlineData("budget-below-scopes")]
    public void Validate_RejectsUnboundedOrInvalidPurgeSettings(string invalid)
    {
        var options = invalid switch
        {
            "retention" => Sut with { Retention = TimeSpan.Zero },
            "interval" => Sut with { Interval = TimeSpan.Zero },
            "retention-too-long" => Sut with { Retention = TimeSpan.MaxValue },
            "interval-too-long" => Sut with { Interval = TimeSpan.FromDays(31) },
            "batch" => Sut with { BatchSize = 1001 },
            "budget" => Sut with { MaxBatchesPerRun = 101 },
            "duplicate" => Sut with { RetiredVersions = ["1", "1"] },
            "invalid-version" => Sut with { RetiredVersions = ["bad/version"] },
            "too-many-versions" => Sut with { RetiredVersions = Enumerable.Range(0, 17).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray() },
            _ => Sut with { MaxBatchesPerRun = 1, RetiredVersions = ["1"] },
        };

        var error = Assert.Throws<KaleidoConfigurationException>(() => ((IKaleidoOptions)options).Validate());
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

    [Fact]
    public void Snapshot_CopiesRetiredVersions()
    {
        var versions = new[] { "1" };
        var snapshot = (Sut with { RetiredVersions = versions }).Snapshot();
        versions[0] = "2";

        Assert.Equal(["1"], snapshot.RetiredVersions);
    }
}

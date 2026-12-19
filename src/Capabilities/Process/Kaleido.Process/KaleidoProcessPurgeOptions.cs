namespace Kaleido.Process;

/// <summary>Options for explicitly enabled, bounded Process state cleanup.</summary>
public sealed record KaleidoProcessPurgeOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Process:Purge";

    void IKaleidoOptions.Validate() => Validate(this);

    /// <summary>Age of a terminal state since its last saved update before cleanup. Defaults to 90 days.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromDays(90);

    /// <summary>Time between bounded cleanup sweeps. Defaults to one day.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromDays(1);

    /// <summary>Maximum states deleted by one store call. Defaults to 500.</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>Maximum store calls in one sweep across all versions. Defaults to 20.</summary>
    public int MaxBatchesPerRun { get; init; } = 20;

    /// <summary>Additional versions of this service to purge, explicitly approved by its host.</summary>
    public IReadOnlyList<string> RetiredVersions { get; init; } = [];

    internal KaleidoProcessPurgeOptions Snapshot() => this with { RetiredVersions = [.. RetiredVersions] };

    internal static void Validate(KaleidoProcessPurgeOptions options)
    {
        if (options.Retention <= TimeSpan.Zero || options.Retention > TimeSpan.FromDays(36500)
            || options.Interval <= TimeSpan.Zero || options.Interval > TimeSpan.FromDays(30)
            || options.BatchSize is < 1 or > 1000 || options.MaxBatchesPerRun is < 1 or > 100
            || options.RetiredVersions is null or { Count: > 16 }
            || options.RetiredVersions.Any(version => !KaleidoServiceOptions.IsValidServiceVersion(version))
            || options.RetiredVersions.ToHashSet(StringComparer.Ordinal).Count != options.RetiredVersions.Count
            || options.MaxBatchesPerRun < options.RetiredVersions.Count + 1)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Kaleido:Process:Purge requires retention up to 100 years, interval up to 30 days, batch size 1..1000, maximum batches 1..100, and up to 16 distinct retired versions with at least one batch per version.");
        }
    }
}

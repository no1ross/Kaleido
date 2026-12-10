using Kaleido.Exceptions;

namespace Kaleido.Grpc.Client;

/// <summary>Bounds same-call gRPC retries and circuit breaking for an approved origin.</summary>
public sealed record KaleidoGrpcResilienceOptions : KaleidoResilienceSettings, IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Grpc:Resilience";

    void IKaleidoOptions.Validate()
    {
        KaleidoResilienceSettings.Validate(this, "Kaleido:Grpc:Resilience", ConfigurationErrorCodes.InvalidOptions);
        if (TotalTimeout <= TimeSpan.Zero || MaxRetryDelay <= TimeSpan.Zero)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Kaleido:Grpc:Resilience requires positive TotalTimeout and MaxRetryDelay.");
        }
    }

    /// <summary>Whether the pipeline is active. Defaults to true.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Maximum time for all attempts and waits. Defaults to 30 seconds.</summary>
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound on a server-requested retry delay. Defaults to five seconds.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(5);
}

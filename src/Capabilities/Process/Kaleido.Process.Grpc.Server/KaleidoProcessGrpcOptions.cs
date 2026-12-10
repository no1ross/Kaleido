namespace Kaleido.Process.Grpc.Server;

/// <summary>Process gRPC response and idempotency retention settings, independent of HTTP replay bytes.</summary>
public sealed record KaleidoProcessGrpcOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Process:Grpc";

    void IKaleidoOptions.Validate() => Validate(this);

    /// <summary>Whether execution replies include framework diagnostics alongside business messages.</summary>
    public bool IncludeFrameworkMessages { get; init; }

    /// <summary>How long a completed gRPC protobuf answer remains replayable.</summary>
    public TimeSpan IdempotencyRetention { get; init; } = TimeSpan.FromHours(24);

    /// <summary>How long a newly admitted gRPC request counts as in progress.</summary>
    public TimeSpan IdempotencyLease { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long an unknown result blocks an unsafe re-execution.</summary>
    public TimeSpan IdempotencyUnknownOutcomeRetention { get; init; } = TimeSpan.FromDays(7);

    internal static void Validate(KaleidoProcessGrpcOptions options)
    {
        if (options.IdempotencyRetention <= TimeSpan.Zero || options.IdempotencyLease <= TimeSpan.Zero
            || options.IdempotencyUnknownOutcomeRetention < options.IdempotencyLease)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Kaleido:Process:Grpc requires positive idempotency intervals and unknown-outcome retention at least as long as its lease.");
        }
    }
}

namespace Kaleido.DirectTargets;

/// <summary>An approved direct-service origin for one exact service version, without a protocol preference.</summary>
public sealed record KaleidoDirectServiceTarget
{
    /// <summary>The canonical published service name.</summary>
    public required string ServiceName { get; init; }

    /// <summary>The exact published service version; direct clients do not select a current version implicitly.</summary>
    public required string ServiceVersion { get; init; }

    /// <summary>A deployment-configured HTTP(S) origin without a path, credentials, query or fragment; never a Registry-published VIP.</summary>
    public required string BaseUrl { get; init; }
}

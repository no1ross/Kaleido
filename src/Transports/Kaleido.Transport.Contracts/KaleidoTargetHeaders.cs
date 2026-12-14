namespace Kaleido.Transport.Contracts;

/// <summary>Routing selectors for capability calls made through a shared gateway; not caller identity or authorization.</summary>
public static class KaleidoTargetHeaders
{
    /// <summary>The name of the target service selected by the gateway.</summary>
    public const string ServiceName = "X-Kaleido-Target-Service";

    /// <summary>The version of the target service selected by the gateway.</summary>
    public const string ServiceVersion = "X-Kaleido-Target-Version";
}

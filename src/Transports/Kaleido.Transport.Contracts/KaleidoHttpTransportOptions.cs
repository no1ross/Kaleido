namespace Kaleido.Transport.Contracts;

/// <summary>Policy for Kaleido HTTP listeners and caller-credential destinations.</summary>
public enum KaleidoHttpTransport
{
    /// <summary>Require TLS for every Kaleido HTTP hop, including loopback.</summary>
    RequireHttps,

    /// <summary>The host explicitly guarantees that an external platform secures HTTP hops.</summary>
    SecuredByPlatform,
}

/// <summary>Shared transport policy bound from <c>Kaleido:Http</c>.</summary>
public sealed record KaleidoHttpTransportOptions
{
    /// <summary>The HTTP transport security policy. HTTPS is required by default in every environment.</summary>
    public KaleidoHttpTransport Transport { get; init; } = KaleidoHttpTransport.RequireHttps;
}

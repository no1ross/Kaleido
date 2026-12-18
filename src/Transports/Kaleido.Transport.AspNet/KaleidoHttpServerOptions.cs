using Microsoft.AspNetCore.Http;

namespace Kaleido.Transport.AspNet;

/// <summary>HTTP server settings for interpreting inbound correlation identity.</summary>
/// <remarks>The <c>Kaleido:Http</c> configuration section is overlaid on code-provided settings.
/// <see cref="TrustCorrelationIdentity"/> can only be set in code.</remarks>
public sealed record KaleidoHttpServerOptions
{
    /// <summary>The HTTP server configuration section.</summary>
    public const string SectionName = "Kaleido:Http";

    /// <summary>
    /// Determines whether identity-bearing correlation headers are trusted. When absent, headers
    /// are trusted without an authentication scheme, or for an authenticated caller.
    /// </summary>
    public Func<HttpContext, bool>? TrustCorrelationIdentity { get; init; }

    /// <summary>HTTPS is required on every Kaleido listener unless platform security is explicitly selected.</summary>
    public KaleidoHttpTransport Transport { get; init; } = KaleidoHttpTransport.RequireHttps;

    /// <summary>IP networks permitted to forward an informational caller chain. No peers are trusted by default outside Development.</summary>
    public KaleidoCallerChainOptions CallerChain { get; init; } = new();

    /// <summary>Always-on anonymous HTTP liveness and readiness route paths.</summary>
    public KaleidoHttpHealthOptions Health { get; init; } = new();
}

/// <summary>Paths for the host's always-on health endpoints.</summary>
public sealed record KaleidoHttpHealthOptions
{
    /// <summary>Path returning host liveness without running dependency checks.</summary>
    public string LivePath { get; init; } = "/health/live";

    /// <summary>Path running only checks tagged <c>ready</c>.</summary>
    public string ReadyPath { get; init; } = "/health/ready";
}

/// <summary>Network trust settings for informational caller-chain forwarding.</summary>
public sealed record KaleidoCallerChainOptions
{
    /// <summary>Explicit IP addresses or CIDR networks allowed to forward a caller chain.</summary>
    public string[] TrustedNetworks { get; init; } = [];
}

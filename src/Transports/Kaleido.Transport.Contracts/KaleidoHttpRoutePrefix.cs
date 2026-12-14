namespace Kaleido.Transport.Contracts;

/// <summary>Builds an optional identity-based path for an external router; Kaleido service-local endpoints do not use it.</summary>
public static class KaleidoHttpRoutePrefix
{
    /// <summary>Builds an external identity-based prefix; local Process, Queryable and Registry paths remain unprefixed.</summary>
    /// <param name="serviceName">The registered service name.</param>
    /// <param name="serviceVersion">The required version served by this host.</param>
    /// <returns>The relative route <c>/{service}/{version}</c> without a trailing slash.</returns>
    /// <exception cref="ArgumentException">Either identifier is empty or whitespace.</exception>
    public static string Service(string serviceName, string serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceVersion);
        return $"/{serviceName.Trim().Trim('/')}/{serviceVersion.Trim().Trim('/')}";
    }
}

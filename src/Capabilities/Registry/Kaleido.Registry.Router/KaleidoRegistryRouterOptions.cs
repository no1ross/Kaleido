namespace Kaleido.Registry.Router;

/// <summary>Trusted destinations and refresh cadence for an optional combined Registry/YARP host.</summary>
/// <remarks>The host owns <c>Kaleido:Registry:Router</c>; a Registry V1 publication never supplies an origin.</remarks>
public sealed record KaleidoRegistryRouterOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Registry:Router";

    void IKaleidoOptions.Validate() => Validate(this);

    /// <summary>Approved service-version origins; removal immediately revokes that destination on this router node.</summary>
    public IReadOnlyList<KaleidoRegistryRouterTargetOptions> Targets { get; init; } = [];

    /// <summary>How often the router refreshes its authoritative view; default one second.</summary>
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromSeconds(1);

    internal KaleidoRegistryRouterOptions Snapshot() => this with { Targets = [.. Targets.Select(target => target with { })] };

    internal static void Validate(KaleidoRegistryRouterOptions options)
    {
        if (options.RefreshInterval <= TimeSpan.Zero || options.RefreshInterval > TimeSpan.FromDays(1) || options.Targets is null)
        {
            throw Invalid();
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in options.Targets)
        {
            if (target is null || !ValidTarget(target) || !keys.Add($"{target.ServiceName}\0{target.ServiceVersion}"))
            {
                throw Invalid();
            }
        }
    }

    internal static void ValidateTransport(KaleidoRegistryRouterOptions options, KaleidoHttpTransport transport)
    {
        if (!Enum.IsDefined(transport))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidHttpOptions,
                "Kaleido:Http:Transport must be RequireHttps or SecuredByPlatform.");
        }

        if (transport == KaleidoHttpTransport.RequireHttps && options.Targets.Any(target =>
            !Uri.TryCreate(target.BaseUrl, UriKind.Absolute, out var address) || !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw Invalid();
        }
    }

    private static bool ValidTarget(KaleidoRegistryRouterTargetOptions target)
    {
        if (!KaleidoServiceOptions.IsValidServiceName(target.ServiceName)
            || !KaleidoServiceOptions.IsValidServiceVersion(target.ServiceVersion)
            || !Uri.TryCreate(target.BaseUrl, UriKind.Absolute, out var origin))
        {
            return false;
        }

        if (origin.Scheme is not ("http" or "https") || origin.UserInfo.Length > 0)
        {
            return false;
        }

        return string.Equals(origin.AbsolutePath, "/", StringComparison.Ordinal)
            && origin.Query.Length == 0 && origin.Fragment.Length == 0;
    }

    private static KaleidoConfigurationException Invalid() => new(ConfigurationErrorCodes.InvalidOptions,
        "Kaleido:Registry:Router requires a positive RefreshInterval (at most one day) and unique service/version targets with an origin-only http(s) BaseUrl without credentials.");
}

/// <summary>A combined router host's approved destination for one exact published service version.</summary>
public sealed record KaleidoRegistryRouterTargetOptions
{
    /// <summary>The validated published service name, never inferred from a Registry document.</summary>
    public required string ServiceName { get; init; }

    /// <summary>The pinned published service version.</summary>
    public required string ServiceVersion { get; init; }

    /// <summary>The absolute http(s) origin with no path, query, fragment or embedded credentials.</summary>
    public required string BaseUrl { get; init; }
}

using Kaleido.Exceptions;

namespace Kaleido.DirectTargets;

/// <summary>Validates trusted direct targets and resolves one explicit service version without discovering destinations.</summary>
public sealed class KaleidoDirectTargets
{
    internal IReadOnlyList<KaleidoDirectServiceTarget> Targets { get; }

    /// <summary>Copies and validates deployment-owned service/version origins without inferring supported protocols.</summary>
    /// <param name="targets">The configured direct service origins, not Registry publications or instance addresses.</param>
    public KaleidoDirectTargets(IEnumerable<KaleidoDirectServiceTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new List<KaleidoDirectServiceTarget>();
        foreach (var target in targets)
        {
            if (target is null || !Valid(target) || !keys.Add($"{target.ServiceName}/{target.ServiceVersion}"))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "Each direct target needs a unique service/version, an origin-only http(s) BaseUrl without credentials and an optional http/grpc Transport.");
            }

            destinations.Add(target with { Transport = target.Transport?.ToLowerInvariant() });
        }

        Targets = destinations.AsReadOnly();
    }

    private static bool Valid(KaleidoDirectServiceTarget target)
    {
        if (!KaleidoServiceOptions.IsValidServiceName(target.ServiceName)
            || !KaleidoServiceOptions.IsValidServiceVersion(target.ServiceVersion)
            || !Uri.TryCreate(target.BaseUrl, UriKind.Absolute, out var origin))
        {
            return false;
        }

        return (target.Transport is null || target.Transport.ToLowerInvariant() is "http" or "grpc")
            && origin.Scheme is "http" or "https" && origin.UserInfo.Length == 0
            && string.Equals(origin.AbsolutePath, "/", StringComparison.Ordinal)
            && origin.Query.Length == 0 && origin.Fragment.Length == 0;
    }

    /// <summary>Returns the sole configured version matching a service, or null when none or several match.</summary>
    /// <param name="serviceName">The published service name.</param>
    /// <param name="serviceVersion">An exact version; null requires exactly one configured version.</param>
    /// <returns>A trusted target or null; no network call or VIP inference occurs.</returns>
    public KaleidoDirectServiceTarget? Find(string serviceName, string? serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        var matches = Targets.Where(target => string.Equals(target.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)
            && (serviceVersion is null || string.Equals(target.ServiceVersion, serviceVersion, StringComparison.Ordinal)))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}

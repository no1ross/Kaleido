using Kaleido.Contracts.Registry.V1;
using Kaleido.Transport.Client.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Client;

internal sealed class RegistryDependencyHealthCheck(
    KaleidoClientOptions options,
    KaleidoDependencyState calls,
    ICentralRegistrySource? source,
    KaleidoLocalRegistryCacheState? cache) : IHealthCheck
{
    internal const string Name = "kaleido-dependencies";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (options.Targets.Count > 0)
        {
            var unavailable = 0;
            var unknown = 0;
            foreach (var target in options.Targets)
            {
                var uri = new Uri(target.BaseUrl, UriKind.Absolute);
                var key = $"/{target.ServiceName.ToLowerInvariant()}/{target.ServiceVersion}|{new Uri(target.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute).AbsoluteUri}";
                if (cache is null || !cache.Entries.TryGetValue(key, out var entry) || entry.Value is null)
                {
                    unknown++;
                    continue;
                }

                switch (calls.Available(uri, options.Resilience.Enabled))
                {
                    case false: unavailable++; break;
                    case null: unknown++; break;
                }
            }

            return Result(options.Targets.Count, unavailable, unknown);
        }

        if (options.BaseUrl is { } gateway && calls.Available(new Uri(gateway, UriKind.Absolute), options.Resilience.Enabled) == false)
        {
            return HealthCheckResult.Unhealthy("The control registry is unavailable.");
        }

        if (source?.HasRead != true)
        {
            return HealthCheckResult.Degraded("Control registry availability is not yet known.");
        }

        var availability = await source.GetAvailabilityAsync(cancellationToken);
        var unavailableCount = availability.Services.Count(x => string.Equals(x.Availability.Status, RegistryAvailabilityNames.Unavailable, StringComparison.Ordinal));
        var unknownCount = availability.Services.Count(x => x.Availability.Status is RegistryAvailabilityNames.Unknown or RegistryAvailabilityNames.NotReported or RegistryAvailabilityNames.Degraded);
        var document = await source.GetAsync(cancellationToken);
        var reported = availability.Services.Select(x => (x.Service.Name.ToUpperInvariant(), x.Service.Version)).ToHashSet();
        var missing = document.Diagnostics.MissingServices.Count
            + document.Services.Count(x => !reported.Contains((x.Id.Name.ToUpperInvariant(), x.Id.Version)));
        unavailableCount += missing;
        if (document.Snapshot.Partial)
        {
            unknownCount++;
        }

        return Result(availability.Services.Count + missing, unavailableCount, unknownCount);
    }

    private static HealthCheckResult Result(int total, int unavailable, int unknown)
    {
        if (unavailable > 0)
        {
            return HealthCheckResult.Unhealthy("One or more observed dependencies are unavailable.");
        }

        if (unknown > 0 || total == 0)
        {
            return HealthCheckResult.Degraded("Dependency availability is partial or unknown.");
        }

        return HealthCheckResult.Healthy("Dependencies are available.");
    }
}

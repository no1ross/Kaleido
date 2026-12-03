using System.Globalization;
using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Server;

// The registry's completeness (#553), separate from its readiness: every expected processor version and
// every service a published step looks up is registered, every version has a ready instance, and no instance
// is still unconfirmed after the registry resumed watching (every registry node was down). Built from the
// store only - the registry never calls an instance - and Degraded, never Unhealthy: the registry keeps
// serving what it has.
internal sealed class RegistryCompletenessHealthCheck(IKaleidoRegistrySource registrations, IRegistryStatusReader statuses) : IHealthCheck
{
    internal const string Name = "kaleido-registry-completeness";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var registry = await registrations.GetAsync(cancellationToken);
        var status = await statuses.GetStatusAsync(cancellationToken);
        var unavailable = Versions(status, RegistryAvailabilityNames.Unavailable);
        var unknown = Versions(status, RegistryAvailabilityNames.Unknown);
        var unconfirmed = status.Services.Sum(x => x.UnknownInstances);
        var missing = registry.Diagnostics.MissingServices.Select(x => x.Service.Version is null ? x.Service.Name : $"{x.Service.Name}/{x.Service.Version}").ToList();
        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["missing"] = missing,
            ["unavailable"] = unavailable,
            ["unknown"] = unknown,
            ["unconfirmedInstances"] = unconfirmed,
        };

        return missing.Count == 0 && unavailable.Count == 0 && unconfirmed == 0
            ? HealthCheckResult.Healthy("Every expected service version is registered and has a ready instance.", data)
            : HealthCheckResult.Degraded(
                string.Create(CultureInfo.InvariantCulture, $"Missing: {Join(missing)}; no ready instance: {Join(unavailable)}; waiting for {unconfirmed} instance(s) to report since the registry resumed (unknown: {Join(unknown)})."),
                data: data);
    }

    private static List<string> Versions(RegistryStatusDocument status, string wanted) =>
        [.. status.Services.Where(x => string.Equals(x.Availability.Status, wanted, StringComparison.Ordinal)).Select(x => $"{x.Service.Name}/{x.Service.Version}")];

    private static string Join(List<string> names) => names.Count == 0 ? "none" : string.Join(", ", names);
}

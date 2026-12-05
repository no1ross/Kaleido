using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Server;

// Apply the authority's per-service availability to an immutable capability document.
internal static class KaleidoRegistryAvailabilityExtensions
{
    public static RegistryDocument WithAvailability(this RegistryDocument registry, RegistryAvailabilityDocument availability)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(availability);

        if (availability.Services.Count == 0)
        {
            return registry with { Snapshot = registry.Snapshot with { GeneratedAt = availability.Snapshot.GeneratedAt } };
        }

        var byVersion = availability.Services.ToDictionary(x => Key(x.Service.Name, x.Service.Version), x => x.Availability, StringComparer.Ordinal);
        return registry with
        {
            Services = [.. registry.Services.Select(x => x with
            {
                Availability = byVersion.GetValueOrDefault(Key(x.Id.Name, x.Id.Version))
                    ?? new AvailabilityDefinition { Status = RegistryAvailabilityNames.Unavailable },
            })],
            Snapshot = registry.Snapshot with { GeneratedAt = availability.Snapshot.GeneratedAt },
        };
    }

    private static string Key(string service, string version) => $"{service.ToLowerInvariant()}/{version}";
}

using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client;

internal interface IKaleidoRegistryTargetResolver
{
    Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion, CancellationToken cancellationToken);
}

internal sealed record KaleidoRegistryTarget(RegistryDocument Registry, RegistryServiceAvailability Service, Uri? Origin = null);

internal sealed class KaleidoRegistryTargetResolver(IKaleidoRegistrySource source) : IKaleidoRegistryTargetResolver
{
    public async Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        var availability = await source.GetAvailabilityAsync(cancellationToken);
        var service = availability.Services.FirstOrDefault(x =>
            string.Equals(x.Service.Name, serviceName, StringComparison.OrdinalIgnoreCase)
            && (serviceVersion is null ? x.IsCurrent : string.Equals(x.Service.Version, serviceVersion, StringComparison.Ordinal)));
        if (service is null)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The central registry has no route for service '{serviceName}' version '{serviceVersion ?? "current"}'.");
        }

        var registry = await source.GetAsync(cancellationToken);
        if (!registry.Services.Any(published => string.Equals(published.Id.Name, service.Service.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(published.Id.Version, service.Service.Version, StringComparison.Ordinal)))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The central registry has no published bindings for service '{serviceName}' version '{service.Service.Version}'.");
        }

        return new KaleidoRegistryTarget(registry, service);
    }
}

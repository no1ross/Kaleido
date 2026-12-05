using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client;

internal interface IKaleidoRegistryTargetResolver
{
    Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion, IReadOnlyCollection<string> supportedTransports, CancellationToken cancellationToken);
}

internal sealed record KaleidoRegistryTarget(RegistryDocument Registry, RegistryServiceAvailability Service, TransportRouteDefinition Transport, Uri? Origin = null);

internal sealed class KaleidoRegistryTargetResolver(IKaleidoRegistrySource source, IKaleidoTransportSelector selector) : IKaleidoRegistryTargetResolver
{
    public async Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion, IReadOnlyCollection<string> supportedTransports, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentNullException.ThrowIfNull(supportedTransports);

        var availability = await source.GetAvailabilityAsync(cancellationToken);
        var service = availability.Services.FirstOrDefault(x =>
            string.Equals(x.Service.Name, serviceName, StringComparison.OrdinalIgnoreCase)
            && (serviceVersion is null ? x.IsCurrent : string.Equals(x.Service.Version, serviceVersion, StringComparison.Ordinal)));
        if (service is null)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The central registry has no route for service '{serviceName}' version '{serviceVersion ?? "current"}'.");
        }

        var routes = service.Routing
            .Where(x => string.Equals(x.Service.Name, service.Service.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Service.Version, service.Service.Version, StringComparison.Ordinal))
            .SelectMany(x => x.Transports).ToArray();
        var transport = selector.Select(routes, supportedTransports)
            ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The central registry has no supported transport for service '{serviceName}' version '{service.Service.Version}'.");
        return new KaleidoRegistryTarget(await source.GetAsync(cancellationToken), service, transport);
    }
}

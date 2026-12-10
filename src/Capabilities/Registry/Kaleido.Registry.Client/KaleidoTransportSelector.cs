using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client;

internal interface IKaleidoTransportSelector
{
    TransportRouteDefinition? Select(IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> available);
}

internal sealed class KaleidoTransportSelector : IKaleidoTransportSelector
{
    public TransportRouteDefinition? Select(
        IReadOnlyCollection<TransportRouteDefinition> routes,
        IReadOnlyCollection<string> available)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(available);

        var requested = available.Count == 1 ? available.Single() : null;
        if (!string.Equals(requested, "grpc", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(requested, "http", StringComparison.OrdinalIgnoreCase))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A client must register exactly one supported transport: grpc or http.");
        }

        return routes.FirstOrDefault(route => string.Equals(route.Transport, requested, StringComparison.OrdinalIgnoreCase));
    }

}

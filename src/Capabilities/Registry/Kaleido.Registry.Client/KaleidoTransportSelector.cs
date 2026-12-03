using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client;

internal interface IKaleidoTransportSelector
{
    TransportRouteDefinition? Select(IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> available);

    bool CanFallback(bool wasSent, bool isRead, bool hasIdempotencyKey);

    TransportRouteDefinition? Fallback(IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> available,
        string attemptedTransport, bool wasSent, bool isRead, bool hasIdempotencyKey);
}

internal sealed class KaleidoTransportSelector : IKaleidoTransportSelector
{
    public TransportRouteDefinition? Select(
        IReadOnlyCollection<TransportRouteDefinition> routes,
        IReadOnlyCollection<string> available)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(available);

        foreach (var preferred in new[] { "grpc", "http" })
        {
            if (available.Any(x => string.Equals(x, preferred, StringComparison.OrdinalIgnoreCase))
                && routes.FirstOrDefault(x => string.Equals(x.Transport, preferred, StringComparison.OrdinalIgnoreCase)) is { } route)
            {
                return route;
            }
        }

        return null;
    }

    public bool CanFallback(bool wasSent, bool isRead, bool hasIdempotencyKey) =>
        !wasSent || isRead || hasIdempotencyKey;

    public TransportRouteDefinition? Fallback(IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> available,
        string attemptedTransport, bool wasSent, bool isRead, bool hasIdempotencyKey) =>
        CanFallback(wasSent, isRead, hasIdempotencyKey)
            ? Select([.. routes.Where(x => !string.Equals(x.Transport, attemptedTransport, StringComparison.OrdinalIgnoreCase))], available)
            : null;
}

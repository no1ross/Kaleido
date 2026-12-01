namespace Kaleido.Contracts.Registry.V1;

/// <summary>Groups the published transport routes of one logical service version.</summary>
/// <remarks>Service identity is independent of transport; route details never identify a deployed instance or physical origin.</remarks>
public sealed record RouteDefinition
{
    /// <summary>The exact service version for which these transport routes are published.</summary>
    public required ServiceReference Service { get; init; }

    /// <summary>The transports through which the service version can be reached.</summary>
    /// <remarks>Each entry holds details for its own transport; an empty collection publishes no route. A consumer selects only a transport it understands.</remarks>
    public IReadOnlyList<TransportRouteDefinition> Transports { get; init; } = [];
}

/// <summary>One named transport and the routing details specific to that transport.</summary>
public sealed record TransportRouteDefinition
{
    /// <summary>The transport identifier; V1 currently defines <c>http</c>.</summary>
    /// <remarks>Its value tells a consumer which transport detail it may interpret; no gRPC detail shape has been defined in V1.</remarks>
    public required string Transport { get; init; }

    /// <summary>The HTTP routing root when <see cref="Transport"/> is <c>http</c>.</summary>
    /// <remarks>It has no meaning for another transport and contains no backend location.</remarks>
    public HttpRouteDefinition? Http { get; init; }
}

/// <summary>The local route root under which a service exposes its HTTP capability operations.</summary>
public sealed record HttpRouteDefinition
{
    /// <summary>The service-relative root, currently <c>/</c>, applied to published HTTP operation paths.</summary>
    /// <remarks>It is not a host address or a prefix assembled from service name/version; a caller or router supplies an approved destination separately.</remarks>
    public required string BasePath { get; init; }
}

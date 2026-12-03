using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Http.Client;

internal static class QueryablePublishedHttpRoute
{
    internal static string RequirePath(this TransportRouteDefinition route, string? path, string sourceId, string? viewId = null)
    {
        var segments = path?.Split('/');
        if (path is null || !string.Equals(route.Transport, "http", StringComparison.Ordinal) || !string.Equals(route.Http?.BasePath, "/", StringComparison.Ordinal) || !SafePath(path)
            || segments is null || segments.Length != (viewId is null ? 4 : 5)
            || !string.Equals(segments[1], "queryable", StringComparison.Ordinal)
            || !string.Equals(segments[2], sourceId.ToLowerInvariant(), StringComparison.Ordinal)
            || !string.Equals(segments[^1], "query", StringComparison.Ordinal)
            || (viewId is not null && !string.Equals(segments[3], viewId.ToLowerInvariant(), StringComparison.Ordinal)))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                "The Registry did not publish a safe local Queryable HTTP path for this service version.");
        }

        return path;
    }

    private static bool SafePath(string? path) =>
        path is { Length: > 1 }
        && path[0] == '/' && path[1] != '/'
        && path.IndexOfAny(['%', '\\', '?', '#']) < 0
        && path.Split('/').Skip(1).All(segment => segment.Length > 0 && segment is not ("." or ".."));
}

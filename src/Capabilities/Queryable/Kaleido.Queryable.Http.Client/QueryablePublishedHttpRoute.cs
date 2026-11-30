namespace Kaleido.Queryable.Http.Client;

internal static class QueryablePublishedHttpRoute
{
    internal static string RequirePath(string? path, string gatewayRoute)
    {
        if (path is null || !string.Equals(gatewayRoute, "/", StringComparison.Ordinal) || !SafePath(path)
            || !path.StartsWith("/queryable/", StringComparison.Ordinal))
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

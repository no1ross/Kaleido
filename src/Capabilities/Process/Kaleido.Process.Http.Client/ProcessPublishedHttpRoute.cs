using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Process.Http.Client;

internal static class ProcessPublishedHttpRoute
{
    internal static string RequirePath(this TransportRouteDefinition route, string? path, string operation, string method, bool stepRoute = false)
    {
        if (path is null || !string.Equals(route.Transport, "http", StringComparison.Ordinal)
            || !string.Equals(route.Http?.BasePath, "/", StringComparison.Ordinal) || !SafePath(path))
        {
            throw Unavailable();
        }

        var state = string.Equals(operation, "state", StringComparison.Ordinal)
            && string.Equals(method, "GET", StringComparison.Ordinal)
            && string.Equals(path, "/processes/{processId}", StringComparison.Ordinal);
        var step = path.StartsWith("/processes/steps/", StringComparison.Ordinal)
            && path.Split('/').Length == 4 && path.IndexOfAny(['{', '}']) < 0;
        var execute = string.Equals(operation, "execute", StringComparison.Ordinal)
            && string.Equals(method, "POST", StringComparison.Ordinal)
            && (stepRoute ? step : string.Equals(path, "/processes/execute", StringComparison.Ordinal));
        return state || execute ? path : throw Unavailable();
    }

    internal static string ProcessState(this TransportRouteDefinition route, string? template, Guid processId)
    {
        var safe = route.RequirePath(template, "state", "GET");
        const string token = "{processId}";
        if (!string.Equals(safe.Split('/').LastOrDefault(), token, StringComparison.Ordinal)
            || safe.IndexOf(token, StringComparison.Ordinal) != safe.LastIndexOf(token, StringComparison.Ordinal))
        {
            throw Unavailable();
        }

        return safe.Replace(token, processId.ToString("D"), StringComparison.Ordinal);
    }

    private static bool SafePath(string? path) =>
        path is { Length: > 1 }
        && path[0] == '/' && path[1] != '/'
        && path.IndexOfAny(['%', '\\', '?', '#']) < 0
        && path.Split('/').Skip(1).All(segment => segment.Length > 0 && segment is not ("." or ".."));

    private static KaleidoRegistryClientException Unavailable() =>
        new(RegistryClientErrorCodes.RouteUnavailable,
            "The Registry did not publish a safe local Process HTTP path for this service version.");
}

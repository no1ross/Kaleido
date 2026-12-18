using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Transport.AspNet;

internal static class KaleidoHealthEndpointRouteBuilderExtensions
{
    internal sealed class MappingState
    {
        internal bool _mapped;
    }

    internal static void MapKaleidoHealth(this IEndpointRouteBuilder endpoints)
    {
        var services = endpoints.ServiceProvider;
        var state = services.GetService<MappingState>();
        if (state is null)
        {
            return;
        }

        lock (state)
        {
            if (state._mapped)
            {
                return;
            }

            var options = services.GetRequiredService<KaleidoHttpServerOptions>().Health;
            endpoints.MapHealthChecks(options.LivePath, new() { Predicate = _ => false }).AllowAnonymous();
            endpoints.MapHealthChecks(options.ReadyPath, new()
            {
                Predicate = check => check.Tags.Contains("ready", StringComparer.Ordinal),
            }).AllowAnonymous();
            state._mapped = true;
        }
    }

    internal static void ValidateHealth(this KaleidoHttpHealthOptions? options)
    {
        if (options is null || !ValidPath(options.LivePath) || !ValidPath(options.ReadyPath)
            || Overlaps(options.LivePath, options.ReadyPath))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidHttpOptions,
                "Kaleido:Http:Health paths must be distinct rooted literal paths outside the Registry, Process, Queryable and MCP APIs.");
        }
    }

    private static bool ValidPath(string? path) =>
        path is { Length: > 1 } && path[0] == '/' && !path.EndsWith('/')
        && !path.Contains("//", StringComparison.Ordinal)
        && path.Split('/').Skip(1).All(segment => segment is not ("." or "..")
            && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~'))
        && !Overlaps(path, "/registry") && !Overlaps(path, "/processes") && !Overlaps(path, "/queryable")
        && !Overlaps(path, "/mcp");

    private static bool Overlaps(string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase)
        || left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase)
        || right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);
}

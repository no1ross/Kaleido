using Kaleido.Hosting.AspNet;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Router;

/// <summary>Explicitly maps the combined authority and its approved Process/Queryable proxy routes.</summary>
public static class KaleidoRegistryRouterEndpointRouteBuilderExtensions
{
    /// <summary>Maps the authority's fixed Registry endpoints and YARP routes, without proxying <c>/registry</c>.</summary>
    /// <param name="endpoints">The authority host's endpoint builder.</param>
    /// <returns>The same route builder.</returns>
    public static IEndpointRouteBuilder MapKaleidoRegistryRouter(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var router = endpoints.ServiceProvider.GetService<RegistryRouterProxyConfigProvider>()
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddCentralRegistryRouter() before mapping the combined Registry router.");
        if (!router.TryMap())
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "The combined Registry router can be mapped only once on this authority host.");
        }

        endpoints.MapKaleido();
        endpoints.MapReverseProxy(proxy =>
        {
            proxy.Use(async (context, next) =>
            {
                if (!ValidSelector(context.Request.Headers[KaleidoTargetHeaders.ServiceName])
                    || !ValidSelector(context.Request.Headers[KaleidoTargetHeaders.ServiceVersion]))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                await next();
            });
            proxy.UseLoadBalancing();
            proxy.Use(async (context, next) =>
            {
                var selected = context.GetReverseProxyFeature();
                if (!router.ApprovedRoute(selected.Route.Config.RouteId, selected.AllDestinations.SingleOrDefault()?.Model.Config.Address))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                await next();
            });
        });
        endpoints.Map("/processes/{**path}", (string? path) => RejectUnpublishedPath(path)).WithOrder(1000);
        endpoints.Map("/queryable/{**path}", (string? path) => RejectUnpublishedPath(path)).WithOrder(1000);
        return endpoints;
    }

    private static IResult RejectUnpublishedPath(string? path) =>
        string.IsNullOrEmpty(path) ? Results.NotFound() : Results.BadRequest();

    private static bool ValidSelector(Microsoft.Extensions.Primitives.StringValues values)
    {
        if (values.Count != 1)
        {
            return false;
        }

        var value = values.ToString();
        return !string.IsNullOrWhiteSpace(value) && value.IndexOfAny([',', ';', '"']) < 0;
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Http.Server;

/// <summary>Maps a versioned local capability catalog separately from the central Registry authority.</summary>
public static class KaleidoLocalRegistryEndpointRouteBuilderExtensions
{
    /// <summary>Maps the caller-filtered local catalog for this service version without central participation.</summary>
    /// <param name="endpoints">The capability service's HTTP route builder.</param>
    /// <returns>The mapped route group.</returns>
    public static RouteGroupBuilder MapKaleidoLocalRegistry(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var services = endpoints.ServiceProvider;
        if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(KaleidoLocalRegistrySource)) != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddLocalRegistryHttpServer() before mapping the local Registry endpoint.");
        }

        var service = services.GetRequiredService<KaleidoServiceOptions>();
        var group = endpoints.MapGroup(KaleidoHttpRoutePrefix.Service(service.ServiceName, service.ServiceVersion) + "/registry")
            .AddEndpointFilter<KaleidoExceptionEndpointFilter>()
            .AddEndpointFilter<Kaleido.Http.Server.Observability.KaleidoCorrelationEndpointFilter>()
            .AddEndpointFilter<KaleidoJsonEndpointFilter>()
            .AddEndpointFilter<Kaleido.Http.Server.Observability.KaleidoCallerContextEndpointFilter>()
            .WithTags("Local registry");
        group.MapGet("", ReadAsync)
            .WithName(KaleidoLocalRegistryEndpointNames.Read)
            .WithSummary("This service version's own capabilities.")
            .Produces<KaleidoRegistry>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesKaleidoErrors();
        return group;
    }

    private static async Task<IResult> ReadAsync(
        HttpContext context,
        KaleidoRegistryService registry,
        KaleidoLocalRegistrySource local,
        KaleidoLocalRegistryReaderPolicy reader,
        CancellationToken cancellationToken)
    {
        var unfiltered = reader.Name is { } policy &&
            (await context.RequestServices.GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(context.User, policy)).Succeeded;
        var catalog = unfiltered
            ? await local.GetAsync(cancellationToken)
            : await registry.GetForCallerAsync(local, refresh: false, cancellationToken);
        return context.RegistryResult(catalog, cacheTtl: null);
    }
}

internal static class KaleidoLocalRegistryEndpointNames
{
    internal const string Read = "KaleidoLocalRegistryRead";
}

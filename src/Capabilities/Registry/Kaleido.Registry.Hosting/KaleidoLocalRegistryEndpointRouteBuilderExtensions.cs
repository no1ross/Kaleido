using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Hosting;

/// <summary>Maps this service's local capability catalog separately from the central Registry authority.</summary>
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

        var group = endpoints.MapGroup("/registry")
            .AddEndpointFilter<KaleidoExceptionEndpointFilter>()
            .AddEndpointFilter<Kaleido.Transport.AspNet.Observability.KaleidoCorrelationEndpointFilter>()
            .AddEndpointFilter<KaleidoJsonEndpointFilter>()
            .AddEndpointFilter<Kaleido.Transport.AspNet.Observability.KaleidoCallerContextEndpointFilter>()
            .WithTags("Local registry");
        group.MapGet("", ReadAsync)
            .WithName(KaleidoLocalRegistryEndpointNames.Read)
            .WithSummary("This service version's own capabilities.")
            .Produces<RegistryDocument>()
            .Produces(StatusCodes.Status304NotModified)
            .Produces<RegistryErrorResponse>(StatusCodes.Status406NotAcceptable)
            .ProducesKaleidoErrors();
        endpoints.MapKaleidoHealth();
        return group;
    }

    private static IResult RegistryResult(HttpContext context, RegistryDocument catalog)
    {
        var revision = catalog.Snapshot.Revision;
        context.Response.Headers.ETag = $"W/\"{revision}\"";
        context.Response.Headers.CacheControl = "private, no-cache";
        if (context.Request.Query.ContainsKey("strict") && catalog.Snapshot.Partial)
        {
            return Results.Json(catalog, KaleidoJsonOptions.Options, statusCode: StatusCodes.Status502BadGateway);
        }

        if (revision is not null && context.Request.GetTypedHeaders().IfNoneMatch?.Any(tag =>
                string.Equals(tag.Tag.ToString(), $"\"{revision}\"", StringComparison.Ordinal) ||
                string.Equals(tag.Tag.ToString(), "*", StringComparison.Ordinal)) == true)
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        return Results.Json(catalog, KaleidoJsonOptions.Options);
    }

    private static IResult UnsupportedVersion() => Results.Json(new RegistryErrorResponse
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Errors = [new RegistryError
        {
            Code = RegistryErrorCodes.UnsupportedContractVersion,
            Source = "registry",
            Message = "This Registry listener does not support the requested contract version.",
        }],
    }, KaleidoJsonOptions.Options, statusCode: StatusCodes.Status406NotAcceptable);

    private static async Task<IResult> ReadAsync(
        HttpContext context,
        KaleidoLocalRegistrySource local,
        IKaleidoAuthorizer authorizer,
        KaleidoLocalRegistryReaderPolicy reader,
        CancellationToken cancellationToken)
    {
        if (context.Request.Headers.TryGetValue(RegistryHttpContractHeaders.Version, out var versions)
            && (versions.Count != 1 || !string.Equals(versions[0], RegistryContractNames.Version, StringComparison.Ordinal)))
        {
            return UnsupportedVersion();
        }

        var unfiltered = reader.Name is { } policy &&
            (await context.RequestServices.GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(context.User, policy)).Succeeded;
        var catalog = unfiltered
            ? await local.GetAsync(cancellationToken)
            : await local.GetForCallerAsync(authorizer, context, cancellationToken);
        return RegistryResult(context, catalog);
    }
}

internal static class KaleidoLocalRegistryEndpointNames
{
    internal const string Read = "KaleidoLocalRegistryRead";
}

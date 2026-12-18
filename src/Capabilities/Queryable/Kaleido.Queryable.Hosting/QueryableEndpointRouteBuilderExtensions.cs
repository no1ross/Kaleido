using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry;
using Kaleido.Queryable.Registry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Queryable.Hosting;

/// <summary>
/// Provides endpoint registration extensions for Kaleido Queryable.
/// </summary>
public static partial class QueryableEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps all Kaleido Queryable endpoints and returns the route group so hosts can
    /// compose conventions (e.g. <c>.RequireAuthorization()</c>) onto every endpoint.
    /// </summary>
    /// <remarks>
    /// Every query source gets <c>{source}/query</c>; every local view gets
    /// <c>{source}/{view}/query</c>. All sources are mapped the same way — how a source fulfils
    /// the query is not visible to the caller.
    /// </remarks>
    public static RouteGroupBuilder MapQueryable(
        this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var sources = endpoints.ServiceProvider.GetService<IQuerySourceRegistry>();
        var views = endpoints.ServiceProvider.GetService<IQueryViewRegistry>();
        var definitions = endpoints.ServiceProvider.GetService<IQueryableV1Definitions>();

        if (sources is null || views is null || definitions is null)
        {
            throw new KaleidoConfigurationException(
                QueryableErrorCodes.InvalidRegistration,
                "Cannot map Queryable endpoints: Queryable runtime is not registered. " +
                "Call AddQueryable() before mapping Queryable endpoints.");
        }

        var serverOptions = endpoints.ServiceProvider.GetRequiredService<KaleidoServerOptions>();
        var serviceName = endpoints.ServiceProvider.GetRequiredService<KaleidoServiceOptions>().ServiceName;

        var logger =
            endpoints.ServiceProvider
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("Kaleido.Queryable.Startup");

        const string routePrefix = QueryableContractUrls.QueryablePrefix;

        var group =
            endpoints.MapGroup(
                routePrefix)
            .AddEndpointFilter<KaleidoExceptionEndpointFilter>()
            .AddEndpointFilter<KaleidoCorrelationEndpointFilter>()
            .AddEndpointFilter<KaleidoJsonEndpointFilter>()
            .AddEndpointFilter<KaleidoCallerContextEndpointFilter>();

        LogQueryableMapped(logger, routePrefix, sources.Registrations.Count, views.Registrations.Count);

        foreach (var source in sources.Registrations)
        {
            var published = definitions.Source(source.SourceType);
            var authorization = ToAuthorization(published.Access, serviceName);
            if (serverOptions.AuthorizationMode != KaleidoAuthorizationMode.ZeroTrust || authorization.IsExplicit())
            {
                group.MapQuerySource(source, published, authorization, definitions, serverOptions);
            }

            // A view's effective V1 access is independent of direct source access.
            foreach (var view in views.Registrations.Where(x => x.SourceType == source.SourceType))
            {
                var viewDefinition = definitions.View(view.QueryViewType);
                var viewAuthorization = ToAuthorization(viewDefinition.Access, serviceName);
                if (serverOptions.AuthorizationMode != KaleidoAuthorizationMode.ZeroTrust || viewAuthorization.IsExplicit())
                {
                    group.MapQueryView(source, published, view, viewDefinition, viewAuthorization, definitions, serverOptions);
                }
            }
        }

        endpoints.MapKaleidoHealth();
        return group;
    }

    private static void MapQueryView(
        this IEndpointRouteBuilder endpoints,
        QuerySourceRegistration source,
        QueryableDefinition published,
        QueryViewRegistration view,
        QueryableViewDefinition viewDefinition,
        AuthorizationMetadata authorization,
        IQueryableV1Definitions definitions,
        KaleidoServerOptions options)
    {
        var method = typeof(QueryableEndpointRouteBuilderExtensions)
            .GetMethod(
                nameof(MapTypedQueryEndpoint),
                BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new KaleidoFrameworkException(
                FrameworkErrorCodes.ReflectionError,
                $"Method '{nameof(MapTypedQueryEndpoint)}' not found.");

        method
            .MakeGenericMethod(
                view.QueryViewType,
                view.ViewType,
                view.ViewParametersType)
            .Invoke(
                null,
                [
                    endpoints,
                    QueryableRoutePaths.QueryViewQuery(
                        published.Id.ToLowerInvariant(),
                        viewDefinition.Id.ToLowerInvariant()),
                    source,
                    published,
                    viewDefinition,
                    authorization,
                    definitions,
                    options,
                ]);
    }

    private static void MapQuerySource(
        this IEndpointRouteBuilder endpoints,
        QuerySourceRegistration source,
        QueryableDefinition published,
        AuthorizationMetadata authorization,
        IQueryableV1Definitions definitions,
        KaleidoServerOptions options)
    {
        var method = typeof(QueryableEndpointRouteBuilderExtensions)
            .GetMethod(
                nameof(MapTypedSourceEndpoint),
                BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new KaleidoFrameworkException(
                FrameworkErrorCodes.ReflectionError,
                $"Method '{nameof(MapTypedSourceEndpoint)}' not found.");

        method
            .MakeGenericMethod(
                source.SourceType,
                source.ResultType,
                source.ParametersType)
            .Invoke(
                null,
                [
                    endpoints,
                    QueryableRoutePaths.QuerySourceQuery(published.Id.ToLowerInvariant()),
                    source,
                    published,
                    authorization,
                    definitions,
                    options,
                ]);
    }

    private static void MapTypedQueryEndpoint<TQueryView, TView, TViewParameters>(
        IEndpointRouteBuilder endpoints,
        string route,
        QuerySourceRegistration source,
        QueryableDefinition published,
        QueryableViewDefinition viewDefinition,
        AuthorizationMetadata authorization,
        IQueryableV1Definitions definitions,
        KaleidoServerOptions options)
        where TQueryView : class
        where TView : class
        where TViewParameters : class
    {
        var fields = published.Fields;

        endpoints.MapPost(
                route,
                async (
                    KaleidoJsonBody<QueryApiRequest<TViewParameters>> body,
                    IQueryableService queryable,
                    CancellationToken cancellationToken) =>
                {
                    var request = body.Value;

                    return Results.Ok(
                        await queryable.QueryAsync<TQueryView, TView>(
                            new QueryRequest<TViewParameters>(
                                ViewParameters: request.Parameters,
                                Query: request.Query.ToQueryBody(fields, source.QueryContextType, definitions)),
                            cancellationToken));
                })
            .WithKaleidoAuthorization(authorization, options)
            .WithName(
                QueryableEndpointNames.QueryViewEndpointName(
                    published.Id.ToLowerInvariant(),
                    viewDefinition.Id.ToLowerInvariant()))
            .WithTags(
                $"{published.DisplayName ?? published.Id} - {viewDefinition.DisplayName ?? viewDefinition.Id}")
            .WithSummary(
                $"Query {viewDefinition.DisplayName ?? viewDefinition.Id}.")
            .WithDescription(
                $"Executes a query against the '{viewDefinition.DisplayName ?? viewDefinition.Id}' view.")
            .Accepts<QueryApiRequest>(
                "application/json")
            .Produces<QueryResult<TView>>()
            .Produces<KaleidoErrorResponse>(400);
    }

    private static void MapTypedSourceEndpoint<TSource, TResult, TParameters>(
        IEndpointRouteBuilder endpoints,
        string route,
        QuerySourceRegistration source,
        QueryableDefinition published,
        AuthorizationMetadata authorization,
        IQueryableV1Definitions definitions,
        KaleidoServerOptions options)
        where TSource : class
        where TResult : class
        where TParameters : class
    {
        var fields = published.Fields;

        endpoints.MapPost(
                route,
                async (
                    KaleidoJsonBody<QueryApiRequest<TParameters>> body,
                    IQueryableService queryable,
                    CancellationToken cancellationToken) =>
                {
                    var request = body.Value;

                    return Results.Ok(
                        await queryable.QueryAsync<TSource, TResult>(
                            new QueryRequest<TParameters>(
                                ViewParameters: request.Parameters,
                                Query: request.Query.ToQueryBody(fields, source.QueryContextType, definitions)),
                            cancellationToken));
                })
            .WithKaleidoAuthorization(authorization, options)
            .WithName(
                QueryableEndpointNames.QuerySourceEndpointName(
                    published.Id.ToLowerInvariant()))
            .WithTags(
                published.DisplayName ?? published.Id)
            .WithSummary(
                $"Query {published.DisplayName ?? published.Id}.")
            .WithDescription(
                $"Executes a query against the '{published.DisplayName ?? published.Id}' query source.")
            .Accepts<QueryApiRequest>(
                "application/json")
            .Produces<QueryResult<TResult>>()
            .Produces<KaleidoErrorResponse>(400);
    }

    // Only the local contributor's representable V1 access shapes may be mapped to ASP.NET rules.
    private static AuthorizationMetadata ToAuthorization(AccessDefinition? access, string serviceName)
    {
        if (access is null or { Mode: "unspecified", Requirements.Count: 0 })
        {
            return AuthorizationMetadata.Unspecified;
        }

        if (access is { Mode: "anonymous", Requirements.Count: 0 })
        {
            return new AuthorizationMetadata(Policy: null, Roles: []) { AllowAnonymous = true };
        }

        if (access is not { Mode: "restricted", Requirements.Count: >= 1 and <= 2 })
        {
            throw UnsupportedAccess();
        }

        string[] roles = [];
        string? policy = null;
        foreach (var requirement in access.Requirements)
        {
            if (requirement is { Type: "role", Namespace: null, Match: "any" }
                && roles.Length == 0 && requirement.Values.Count > 0
                && requirement.Values.All(value => !string.IsNullOrWhiteSpace(value)))
            {
                roles = requirement.Values.ToArray();
            }
            else if (requirement is { Type: "policy-reference", Match: "all" }
                && string.Equals(requirement.Namespace, serviceName, StringComparison.Ordinal) && policy is null && requirement.Values.Count == 1
                && !string.IsNullOrWhiteSpace(requirement.Values[0]))
            {
                policy = requirement.Values[0];
            }
            else
            {
                throw UnsupportedAccess();
            }
        }

        return new AuthorizationMetadata(policy, roles);
    }

    private static KaleidoConfigurationException UnsupportedAccess() =>
        new(QueryableErrorCodes.InvalidRegistration, "Queryable V1 access cannot be represented by local authorization.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Queryable mapped at route prefix {RoutePrefix} with {QuerySourceCount} query sources and {QueryViewCount} views.")]
    private static partial void LogQueryableMapped(ILogger logger, string routePrefix, int querySourceCount, int queryViewCount);
}

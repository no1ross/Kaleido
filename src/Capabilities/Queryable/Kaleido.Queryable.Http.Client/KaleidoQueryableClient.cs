using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Http.Client;

// Queries resolve published source and view bindings from the selected registry.
internal sealed class KaleidoQueryableClient(
    string serviceName,
    string? serviceVersion,
    IKaleidoRegistryTargetResolver targets,
    IHttpClientFactory httpClientFactory,
    IKaleidoInboundCallerAccessor inboundCaller,
    IKaleidoCorrelationContextAccessor correlation,
    KaleidoServiceOptions localServiceOptions)
    : IKaleidoQueryableClient
{
    internal const string ClientName = "kaleido-queryable";

    public async Task<QueryResult<TView>> QueryViewAsync<TParameters, TView>(
        string source,
        string view,
        QueryRequest<TParameters> request,
        CancellationToken cancellationToken)
        where TParameters : class
        where TView : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(view);
        ArgumentNullException.ThrowIfNull(request);
        var (published, target) = await SourceAsync(source, cancellationToken);
        var views = published.Views.Where(x => string.Equals(x.Id, view, StringComparison.Ordinal)).Take(2).ToArray();
        if (views.Length != 1)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Registry does not publish one view '{view}' on source '{source}' in service '{serviceName}'.");
        }

        return await QueryAsync<TView>(QueryPath(views[0].Bindings, target.Transport, published.Id, views[0].Id), target,
            $"Query of view '{view}' on source '{source}' in '{serviceName}'",
            new QueryApiRequest<TParameters>(request.ViewParameters, request.Query.ToApiBody()), cancellationToken);
    }

    public Task<QueryResult<TResult>> QuerySourceAsync<TResult>(
        string source,
        QueryRequest request,
        CancellationToken cancellationToken)
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(request);
        return QuerySourceCoreAsync<TResult>(source, new QueryApiRequest(request.Query.ToApiBody()), cancellationToken);
    }

    public Task<QueryResult<TResult>> QuerySourceAsync<TParameters, TResult>(
        string source,
        QueryRequest<TParameters> request,
        CancellationToken cancellationToken)
        where TParameters : class
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(request);
        return QuerySourceCoreAsync<TResult>(source, new QueryApiRequest<TParameters>(request.ViewParameters, request.Query.ToApiBody()), cancellationToken);
    }

    private async Task<QueryResult<TResult>> QuerySourceCoreAsync<TResult>(string source, object request, CancellationToken cancellationToken)
        where TResult : class
    {
        var (published, target) = await SourceAsync(source, cancellationToken);
        return await QueryAsync<TResult>(QueryPath(published.Bindings, target.Transport, published.Id), target,
            $"Query of source '{source}' in '{serviceName}'", request, cancellationToken);
    }

    private static string QueryPath(IReadOnlyList<BindingDefinition> bindings, TransportRouteDefinition route, string sourceId, string? viewId = null)
    {
        var operations = bindings.Where(x => string.Equals(x.Transport, "http", StringComparison.Ordinal)
                && string.Equals(x.Operation, "query", StringComparison.Ordinal)
                && x.Http is not null && string.Equals(x.Http.Method, "POST", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return operations.Length == 1
            ? route.RequirePath(operations[0].Http?.Path, sourceId, viewId)
            : throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                "The Registry does not publish one HTTP POST query operation for this capability.");
    }

    private async Task<(QueryableDefinition Source, KaleidoRegistryTarget Target)> SourceAsync(string source, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var target = await targets.ResolveAsync(serviceName, serviceVersion, ["http"], cancellationToken);
        var services = target.Registry.Services.Where(x =>
            string.Equals(x.Id.Name, target.Service.Service.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Id.Version, target.Service.Service.Version, StringComparison.Ordinal)).Take(2).ToArray();
        if (services.Length != 1)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Registry does not publish one service '{target.Service.Service.Name}' version '{target.Service.Service.Version}'.");
        }

        var published = services[0].Queryables.Where(x => string.Equals(x.Id, source, StringComparison.Ordinal)).Take(2).ToArray();
        return published.Length == 1
            ? (published[0], target)
            : throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Registry does not publish one source '{source}' on service '{serviceName}' version '{target.Service.Service.Version}'.");
    }

    private async Task<QueryResult<TResult>> QueryAsync<TResult>(string path, KaleidoRegistryTarget target, string description, object body, CancellationToken cancellationToken)
        where TResult : class
    {
        var relative = path.TrimStart('/');
        using var request = new HttpRequestMessage(HttpMethod.Post,
            target.Origin is { } origin ? new Uri(origin, relative) : new Uri(relative, UriKind.Relative))
        {
            Content = JsonContent.Create(body, body.GetType(), options: KaleidoJsonOptions.Options),
        };
        request.Options.Set(KaleidoClientCallLoggingHandler.TargetService, target.Service.Service.Name);
        if (target.Origin is null)
        {
            request.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, target.Service.Service.Name);
            request.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceVersion, target.Service.Service.Version);
        }
        if (inboundCaller.IsInboundRequest)
        {
            request.Options.Set(KaleidoCallContext.Key, KaleidoCallContext.ForCaller(inboundCaller.Principal, inboundCaller.Credential));
        }
        else
        {
            KaleidoCallContext.MarkServiceOwn(request);
        }

        request.StampKaleidoCorrelation(correlation.Current, localServiceName: localServiceOptions.ServiceName);
        using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await response.ToClientFailureAsync($"{description} failed", cancellationToken);
        }

        return await response.Content.ReadFromJsonAsync<QueryResult<TResult>>(KaleidoJsonOptions.Options, cancellationToken)
            ?? throw new KaleidoHttpClientException(HttpClientErrorCodes.EmptyResponse,
                $"{description} succeeded but returned no payload.", response.StatusCode);
    }
}

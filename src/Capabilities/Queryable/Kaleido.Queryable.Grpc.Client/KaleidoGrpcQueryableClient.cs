using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Queryable.Grpc.Client;

internal sealed class KaleidoGrpcQueryableClient(
    string serviceName,
    string? serviceVersion,
    IKaleidoRegistryTargetResolver targets,
    QueryableGrpcChannelFactory channels,
    IKaleidoGrpcChannelPool pool,
    IKaleidoGrpcResilience resilience,
    IKaleidoGrpcCredentialStamper credentials,
    IQueryableGrpcWireMapper mapper,
    IKaleidoCorrelationContextAccessor correlation,
    IKaleidoGrpcCorrelation grpcCorrelation,
    KaleidoServiceOptions localServiceOptions) : IKaleidoQueryableClient
{
    private static readonly string Service = ProtoQueryable.Descriptor.FullName;
    private static readonly string Method = ProtoQueryable.Descriptor.Methods.Single(method =>
        string.Equals(method.Name, "Query", StringComparison.Ordinal)).Name;

    public async Task<QueryResult<TView>> QueryViewAsync<TParameters, TView>(string source, string view,
        QueryRequest<TParameters> request, CancellationToken cancellationToken)
        where TParameters : class where TView : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(view);
        ArgumentNullException.ThrowIfNull(request);
        var (published, target) = await SourceAsync(source, cancellationToken);
        var definition = published.Views.Where(candidate => string.Equals(candidate.Id, view, StringComparison.Ordinal))
            .Take(2).ToArray();
        if (definition.Length != 1)
        {
            throw Missing("view", view);
        }

        RequireBinding(definition[0].Bindings);
        return await ExecuteAsync<TView>(published.Id, definition[0].Id, request, target, cancellationToken);
    }

    public async Task<QueryResult<TResult>> QuerySourceAsync<TResult>(string source, QueryRequest request,
        CancellationToken cancellationToken) where TResult : class =>
        await QuerySourceAsync<EmptyQueryViewParameters, TResult>(source, request, cancellationToken);

    public async Task<QueryResult<TResult>> QuerySourceAsync<TParameters, TResult>(string source,
        QueryRequest<TParameters> request, CancellationToken cancellationToken)
        where TParameters : class where TResult : class
    {
        ArgumentNullException.ThrowIfNull(request);
        var (published, target) = await SourceAsync(source, cancellationToken);
        RequireBinding(published.Bindings);
        return await ExecuteAsync<TResult>(published.Id, view: null, request, target, cancellationToken);
    }

    private async Task<(QueryableDefinition Source, KaleidoRegistryTarget Target)> SourceAsync(string source,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var target = await targets.ResolveAsync(serviceName, serviceVersion, ["grpc"], cancellationToken);
        if (!string.Equals(target.Transport.Transport, "grpc", StringComparison.Ordinal)
            || target.Transport.Http is not null)
        {
            throw Missing("gRPC route", serviceName);
        }

        var services = target.Registry.Services.Where(service =>
            string.Equals(service.Id.Name, target.Service.Service.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(service.Id.Version, target.Service.Service.Version, StringComparison.Ordinal))
            .Take(2).ToArray();
        if (services.Length != 1 || (serviceVersion is not null
            && !string.Equals(serviceVersion, target.Service.Service.Version, StringComparison.Ordinal)))
        {
            throw Missing("service", serviceName);
        }

        var sources = services[0].Queryables.Where(candidate => string.Equals(candidate.Id, source, StringComparison.Ordinal))
            .Take(2).ToArray();
        return sources.Length == 1 ? (sources[0], target) : throw Missing("source", source);
    }

    private static void RequireBinding(IReadOnlyList<BindingDefinition> bindings)
    {
        var matching = bindings.Where(binding => string.Equals(binding.Transport, "grpc", StringComparison.Ordinal)
            && string.Equals(binding.Operation, "query", StringComparison.Ordinal)).Take(2).ToArray();
        if (matching.Length != 1 || matching[0].Http is not null
            || !string.Equals(matching[0].Grpc?.Service, Service, StringComparison.Ordinal)
            || !string.Equals(matching[0].Grpc?.Method, Method, StringComparison.Ordinal))
        {
            throw Missing("Queryable gRPC method", Method);
        }
    }

    private async Task<QueryResult<TResult>> ExecuteAsync<TResult>(string source, string? view, IQueryRequest request,
        KaleidoRegistryTarget target, CancellationToken cancellationToken) where TResult : class
    {
        var origin = target.Origin ?? channels.Gateway ?? throw Missing("configured gateway", serviceName);
        var wire = mapper.ToWire(source, view, request);
        var headers = await credentials.ForCallerAsync(cancellationToken);
        foreach (var entry in grpcCorrelation.Stamp(correlation.Current, localServiceOptions.ServiceName))
        {
            headers.Add(entry);
        }

        if (target.Origin is null)
        {
            headers.Add(KaleidoGrpcMetadataNames.TargetService, target.Service.Service.Name);
            headers.Add(KaleidoGrpcMetadataNames.TargetVersion, target.Service.Service.Version);
        }

        var channel = pool.ForOrigin(origin);
        try
        {
            var reply = await resilience.ExecuteAsync(token => new ProtoQueryable.KaleidoQueryableClient(channel)
                .QueryAsync(wire, headers, cancellationToken: token).ResponseAsync,
                target.Service.Service.Name, target.Service.Service.Version, origin,
                keyedWrite: false, inProgressCode: null, cancellationToken);
            return mapper.FromWire<TResult>(reply);
        }
        catch (RpcException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private static KaleidoRegistryClientException Missing(string part, string name) => new(
        RegistryClientErrorCodes.RouteUnavailable,
        $"The pinned Registry does not publish one valid {part} '{name}' for gRPC.");
}

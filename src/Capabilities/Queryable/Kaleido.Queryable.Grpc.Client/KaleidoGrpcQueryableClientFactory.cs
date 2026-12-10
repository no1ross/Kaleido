using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Client;

internal sealed class KaleidoGrpcQueryableClientFactory(
    IKaleidoRegistryTargetResolver targets,
    QueryableGrpcChannelFactory channels,
    [FromKeyedServices(QueryableGrpcClientServiceCollectionExtensions.ChannelPoolKey)] IKaleidoGrpcChannelPool pool,
    IKaleidoGrpcResilience resilience,
    IKaleidoGrpcCredentialStamper credentials,
    IQueryableGrpcWireMapper mapper,
    IKaleidoCorrelationContextAccessor correlation,
    IKaleidoGrpcCorrelation grpcCorrelation,
    KaleidoServiceOptions localServiceOptions) : IKaleidoQueryableClientFactory
{
    public IKaleidoQueryableClient GetClient(string serviceName) => CreateClient(serviceName, version: null);

    public IKaleidoQueryableClient GetClient(string serviceName, string serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceVersion);
        return CreateClient(serviceName, serviceVersion);
    }

    private KaleidoGrpcQueryableClient CreateClient(string serviceName, string? version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        return new KaleidoGrpcQueryableClient(serviceName, version, targets, channels, pool, resilience, credentials, mapper,
            correlation, grpcCorrelation, localServiceOptions);
    }
}

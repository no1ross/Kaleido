using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Client;

internal sealed class KaleidoGrpcProcessorClientFactory(
    IKaleidoRegistryTargetResolver targets,
    ProcessGrpcChannelFactory channels,
    [FromKeyedServices(ProcessGrpcClientServiceCollectionExtensions.ChannelPoolKey)] IKaleidoGrpcChannelPool pool,
    IKaleidoGrpcResilience resilience,
    IKaleidoGrpcCredentialStamper credentials,
    IProcessV1ProtoMapper mapper,
    IKaleidoCorrelationContextAccessor correlation,
    IKaleidoGrpcCorrelation grpcCorrelation,
    KaleidoServiceOptions localServiceOptions) : IKaleidoProcessorClientFactory
{
    public IKaleidoProcessorClient GetClient(string serviceName) => CreateClient(serviceName, version: null);

    public IKaleidoProcessorClient GetClient(string serviceName, string serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceVersion);
        return CreateClient(serviceName, serviceVersion);
    }

    private KaleidoGrpcProcessorClient CreateClient(string serviceName, string? version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        return new KaleidoGrpcProcessorClient(serviceName, version, targets, channels, pool, resilience, credentials, mapper,
            correlation, grpcCorrelation, localServiceOptions);
    }
}

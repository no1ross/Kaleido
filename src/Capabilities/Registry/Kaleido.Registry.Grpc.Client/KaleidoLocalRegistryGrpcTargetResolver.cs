using Kaleido.Contracts.Registry.V1;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;

namespace Kaleido.Registry.Grpc.Client;

internal sealed class KaleidoLocalRegistryGrpcTargetResolver(
    KaleidoDirectTargets targets,
    IKaleidoTransportSelector selector,
    RegistryGrpcChannelFactory channels,
    KaleidoGrpcTargetCache cache,
    IKaleidoGrpcResilience resilience) : IKaleidoRegistryTargetResolver
{
    public async Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion,
        IReadOnlyCollection<string> supportedTransports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(supportedTransports);
        if (supportedTransports.Count != 1 || !string.Equals(supportedTransports.Single(), "grpc", StringComparison.OrdinalIgnoreCase))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A gRPC Registry resolver must be used by a client explicitly registered for gRPC only.");
        }

        var configured = targets.Find(serviceName, serviceVersion)
            ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"Direct gRPC discovery requires one configured target for service '{serviceName}' version '{serviceVersion ?? "sole"}'.");
        if (string.Equals(configured.Transport, "http", StringComparison.Ordinal))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The direct target for '{serviceName}' cannot be resolved over gRPC.");
        }

        var origin = new Uri(configured.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        var key = $"/{configured.ServiceName}/{configured.ServiceVersion}|{origin.AbsoluteUri}";
        var entry = cache.Entries.GetOrAdd(key, static _ => new KaleidoGrpcTargetCacheEntry());
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (entry.Reader is null)
            {
                var channel = KaleidoGrpcChannelPool.Verify(channels.Create(origin), origin);
                entry.Channel = channel;
                entry.Reader = new KaleidoLocalRegistryGrpcClient(channel,
                    new ServiceReference { Name = configured.ServiceName, Version = configured.ServiceVersion }, origin, resilience);
            }

            var document = entry.Document ?? await entry.Reader.ReadAsync(cancellationToken);
            var transport = selector.Select(document.Routing[0].Transports, ["grpc"]);
            if (transport is null || !string.Equals(transport.Transport, "grpc", StringComparison.OrdinalIgnoreCase)
                || transport.Http is not null)
            {
                throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                    $"The local Registry for '{configured.ServiceName}' version '{configured.ServiceVersion}' did not publish a gRPC route.");
            }

            entry.Document = document;
            return new KaleidoRegistryTarget(document, new RegistryServiceAvailability
            {
                Service = document.Services[0].Id,
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Routing = document.Routing,
            }, transport, origin);
        }
        finally
        {
            entry.Gate.Release();
        }
    }
}

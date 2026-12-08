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
    IKaleidoGrpcResilience resilience,
    TimeProvider time) : IKaleidoRegistryTargetResolver
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(30);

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
        var origin = new Uri(configured.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        var key = $"/{configured.ServiceName}/{configured.ServiceVersion}|{origin.AbsoluteUri}";
        var entry = cache.Entries.GetOrAdd(key, static _ => new KaleidoGrpcTargetCacheEntry());
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (entry.Reader is null)
            {
                var channel = channels.Create(origin);
                if (channel is null)
                {
                    throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                        "The host's gRPC channel factory returned no channel for its approved direct target.");
                }

                entry.Channel = channel;
                entry.Reader = new KaleidoLocalRegistryGrpcClient(channel,
                    new ServiceReference { Name = configured.ServiceName, Version = configured.ServiceVersion }, origin, resilience);
            }

            if (entry.Document is null || time.GetUtcNow() - entry.CheckedAt >= RefreshAfter)
            {
                entry.Document = await entry.Reader.ReadAsync(cancellationToken);
                entry.CheckedAt = time.GetUtcNow();
            }

            var document = entry.Document;
            var transport = selector.Select(document.Routing[0].Transports, ["grpc"]);
            if (transport is null || transport.Http is not null)
            {
                throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                    $"The local Registry for '{configured.ServiceName}' version '{configured.ServiceVersion}' did not publish a gRPC route.");
            }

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

using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Clients.Hosting;

internal sealed class ConfiguredQueryableClientFactory(
    KaleidoDirectTargets targets,
    [FromKeyedServices("http")] IKaleidoQueryableClientFactory http,
    [FromKeyedServices("grpc")] IKaleidoQueryableClientFactory grpc) : IKaleidoQueryableClientFactory
{
    public IKaleidoQueryableClient GetClient(string serviceName) => Create(serviceName, serviceVersion: null);

    public IKaleidoQueryableClient GetClient(string serviceName, string serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceVersion);
        return Create(serviceName, serviceVersion);
    }

    private IKaleidoQueryableClient Create(string serviceName, string? serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        var target = targets.Find(serviceName, serviceVersion)
            ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"No approved direct target for service '{serviceName}' version '{serviceVersion ?? "sole"}'.");
        return target.Transport switch
        {
            "http" => http.GetClient(target.ServiceName, target.ServiceVersion),
            "grpc" => grpc.GetClient(target.ServiceName, target.ServiceVersion),
            _ => throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Mixed direct clients require one configured transport per target."),
        };
    }
}

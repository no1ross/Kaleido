using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Clients.Hosting;

internal sealed class MixedDirectRegistryTargetResolver(
    KaleidoDirectTargets targets,
    [FromKeyedServices("http")] IKaleidoRegistryTargetResolver http,
    [FromKeyedServices("grpc")] IKaleidoRegistryTargetResolver grpc) : IKaleidoRegistryTargetResolver
{
    public Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion,
        IReadOnlyCollection<string> supportedTransports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(supportedTransports);
        var configured = targets.Find(serviceName, serviceVersion)
            ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"Direct discovery requires one configured target for service '{serviceName}' version '{serviceVersion ?? "sole"}'.");
        var protocol = configured.Transport ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
            "Mixed direct clients require one configured transport per target.");
        if (supportedTransports.Count != 1 || !string.Equals(supportedTransports.Single(), protocol, StringComparison.Ordinal))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The configured transport for '{configured.ServiceName}' version '{configured.ServiceVersion}' does not match this client.");
        }

        return string.Equals(protocol, "grpc", StringComparison.Ordinal)
            ? grpc.ResolveAsync(serviceName, serviceVersion, ["grpc"], cancellationToken)
            : http.ResolveAsync(serviceName, serviceVersion, ["http"], cancellationToken);
    }
}

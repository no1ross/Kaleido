using Kaleido.Exceptions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Server;

/// <summary>Maps caller-filtered gRPC Registry discovery separately from the app-only local Read RPC.</summary>
public static class KaleidoLocalRegistryDiscoveryGrpcEndpointRouteBuilderExtensions
{
    /// <summary>Maps filtered discovery only after its explicit registration; never exposes the full local catalog.</summary>
    /// <param name="endpoints">The capability service endpoints.</param>
    /// <returns>The mapped discovery endpoint.</returns>
    public static IEndpointConventionBuilder MapKaleidoLocalRegistryDiscoveryGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var registered = endpoints.ServiceProvider.GetService<IServiceProviderIsService>();
        if (registered?.IsService(typeof(IKaleidoLocalRegistrySnapshot)) != true
            || registered.IsService(typeof(IRegistryCallerAccessEvaluator)) != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddLocalRegistryGrpcDiscovery() before mapping caller-filtered Registry discovery.");
        }

        return endpoints.MapGrpcService<KaleidoLocalRegistryDiscoveryGrpcService>();
    }
}

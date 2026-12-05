using Kaleido.Exceptions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Server;

/// <summary>Maps a service's own Registry V1 gRPC read without mapping a central authority.</summary>
public static class KaleidoLocalRegistryGrpcEndpointRouteBuilderExtensions
{
    /// <summary>Maps the policy-protected local Registry read on the service's gRPC host.</summary>
    /// <param name="endpoints">The host's endpoint route builder.</param>
    /// <returns>The mapped gRPC endpoint.</returns>
    public static IEndpointConventionBuilder MapKaleidoLocalRegistryGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (endpoints.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(RegistryGrpcReaderPolicy)) != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddLocalRegistryGrpcServer(readerPolicy) before mapping the local Registry gRPC service.");
        }

        var policy = endpoints.ServiceProvider.GetRequiredService<RegistryGrpcReaderPolicy>();
        return endpoints.MapGrpcService<KaleidoLocalRegistryGrpcService>().RequireAuthorization(policy.Name);
    }
}

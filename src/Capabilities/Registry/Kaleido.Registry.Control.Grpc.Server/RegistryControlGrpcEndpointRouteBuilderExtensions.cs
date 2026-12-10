using Kaleido.Exceptions;
using Kaleido.Registry.Grpc;
using Kaleido.Registry.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Control.Grpc.Server;

/// <summary>Maps central Registry gRPC control and read RPCs without a local capability listener.</summary>
public static class RegistryControlGrpcEndpointRouteBuilderExtensions
{
    /// <summary>Maps the configured authority's versioned protobuf service.</summary>
    /// <param name="endpoints">The central host's endpoint route builder.</param>
    /// <returns>The mapped Registry service endpoint.</returns>
    public static IEndpointConventionBuilder MapKaleidoControlRegistryGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var services = endpoints.ServiceProvider;
        if (services.GetService<IServiceProviderIsService>() is not { } registered
            || !registered.IsService(typeof(IControlRegistry)) || !registered.IsService(typeof(IRegistryV1ProtoMapper)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddControlRegistry() and AddCentralRegistryGrpcServer() before mapping the central gRPC service.");
        }

        if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(IKaleidoRegistryStore)) != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.StoresNotChosen,
                "The central Registry gRPC service requires an explicitly selected Registry store.");
        }

        return endpoints.MapGrpcService<KaleidoControlRegistryGrpcService>();
    }
}

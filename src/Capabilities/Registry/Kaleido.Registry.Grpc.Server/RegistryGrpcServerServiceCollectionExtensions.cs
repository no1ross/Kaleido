using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Grpc.Server;

/// <summary>Registers the service-local Registry gRPC reader without joining a central authority.</summary>
public static class RegistryGrpcServerServiceCollectionExtensions
{
    /// <summary>Installs a gRPC V1 catalog read restricted to the host's app-only reader policy.</summary>
    /// <param name="builder">The capability host.</param>
    /// <param name="readerPolicy">An authorization policy that admits only trusted application readers.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddLocalRegistryGrpcServer(this IKaleidoBuilder builder, string readerPolicy)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (string.IsNullOrWhiteSpace(readerPolicy))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A local Registry gRPC reader must name a host authorization policy for trusted application readers.");
        }

        builder.AddLocalRegistry();
        builder.Services.AddGrpc();
        builder.Services.AddAuthorization();
        builder.Services.TryAddSingleton(new RegistryGrpcReaderPolicy(readerPolicy));
        builder.Services.TryAddSingleton<IRegistryV1ProtoMapper, RegistryV1ProtoMapper>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRegistryV1RouteContributor, GrpcRegistryRouteContributor>());
        return builder;
    }
}

internal sealed record RegistryGrpcReaderPolicy(string Name);

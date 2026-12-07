using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Grpc.Server;
using Kaleido.Server;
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

    /// <summary>Installs caller-filtered Registry V1 discovery without relaxing the separate app-only Read RPC.</summary>
    /// <param name="builder">The capability host with an explicitly selected neutral authorization mode.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddLocalRegistryGrpcDiscovery(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Services.Any(service => service.ServiceType == typeof(KaleidoServerOptions)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddServer() before installing caller-filtered local Registry gRPC discovery.");
        }

        builder.AddLocalRegistry().AddGrpcCorrelation().AddGrpcServerAuthorization();
        builder.Services.AddGrpc();
        builder.Services.TryAddSingleton<IRegistryV1ProtoMapper, RegistryV1ProtoMapper>();
        builder.Services.TryAddScoped<IRegistryCallerAccessEvaluator, LocalRegistryGrpcAccessEvaluator>();
        return builder;
    }
}

internal sealed record RegistryGrpcReaderPolicy(string Name);

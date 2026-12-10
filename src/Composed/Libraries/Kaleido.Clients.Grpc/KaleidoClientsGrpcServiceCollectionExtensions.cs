using Grpc.Net.Client;
using Kaleido.Grpc.Client;
using Kaleido.Process.Client;
using Kaleido.Process.Grpc.Client;
using Kaleido.Queryable.Client;
using Kaleido.Queryable.Grpc.Client;
using Kaleido.Registry.Client;
using Kaleido.Registry.Grpc.Client;

namespace Kaleido.Clients.Grpc;

/// <summary>Composes gRPC-only Process and Queryable callers against an explicitly registered gRPC Registry resolver.</summary>
public static class KaleidoClientsGrpcServiceCollectionExtensions
{
    /// <summary>Installs pinned direct service clients with a separate app-authenticated Registry channel factory.</summary>
    /// <param name="builder">A configured service client builder with approved direct targets.</param>
    /// <param name="createAppReaderChannel">Creates SDK-owned app-authenticated channels for only approved target local Registry reads.</param>
    /// <param name="createCallerChannel">Creates SDK-owned capability channels without a default Authorization header; caller credentials are stamped per call.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcClients(this IKaleidoBuilder builder,
        Func<Uri, GrpcChannel> createAppReaderChannel, Func<Uri, GrpcChannel> createCallerChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createAppReaderChannel);
        ArgumentNullException.ThrowIfNull(createCallerChannel);
        RequireUnregisteredFactories(builder);
        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Direct gRPC clients cannot replace an existing Registry resolver; use the single-factory overload after explicit Registry registration.");
        }

        RequireCredentials(builder);
        return builder.AddLocalRegistryGrpcClient(createAppReaderChannel)
            .AddProcessGrpcClients(createCallerChannel)
            .AddQueryableGrpcClients(createCallerChannel);
    }

    /// <summary>Installs gRPC capability clients after explicit central participation or a separately registered direct gRPC resolver.</summary>
    /// <param name="builder">A configured service client builder with a gRPC Registry resolver already installed.</param>
    /// <param name="createCallerChannel">Creates SDK-owned capability channels without a default Authorization header.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcClients(this IKaleidoBuilder builder, Func<Uri, GrpcChannel> createCallerChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createCallerChannel);
        RequireUnregisteredFactories(builder);
        if (!builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver))
            || !builder.Services.Any(service => service.ServiceType == typeof(RegistryGrpcClientTransportMarker)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Register either a direct gRPC Registry reader or explicit central gRPC participation first.");
        }

        RequireCredentials(builder);
        return builder.AddProcessGrpcClients(createCallerChannel).AddQueryableGrpcClients(createCallerChannel);
    }

    private static void RequireUnregisteredFactories(IKaleidoBuilder builder)
    {
        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoProcessorClientFactory)
            || service.ServiceType == typeof(IKaleidoQueryableClientFactory)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Process and Queryable clients must each select only one explicit transport.");
        }
    }

    private static void RequireCredentials(IKaleidoBuilder builder)
    {
        if (!builder.Services.Any(service => service.ServiceType == typeof(IKaleidoGrpcCredentials)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Register an explicit gRPC service/caller credential provider before composing capability clients.");
        }
    }
}

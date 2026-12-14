using Grpc.Net.Client;
using Kaleido.Clients.Hosting;
using Kaleido.DirectTargets;
using Kaleido.Grpc.Client;
using Kaleido.Process.Client;
using Kaleido.Process.Grpc.Client;
using Kaleido.Queryable.Client;
using Kaleido.Queryable.Grpc.Client;
using Kaleido.Registry.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.Configuration;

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
        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver)
            && service.ServiceKey is null)
            && !builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver)
                && Equals(service.ServiceKey, "http")))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Direct gRPC clients cannot replace an existing non-HTTP Registry resolver.");
        }

        RequireCredentials(builder);
        builder.AddLocalRegistryGrpcClient(createAppReaderChannel)
            .AddProcessGrpcClients(createCallerChannel)
            .AddQueryableGrpcClients(createCallerChannel);
        var configured = builder.Configuration.GetSection("Kaleido:Targets").Get<KaleidoDirectServiceTarget[]>() ?? [];
        MixedClientRegistration.EnableIfBoth(builder.Services, configured);
        return builder;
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
        builder.AddProcessGrpcClients(createCallerChannel).AddQueryableGrpcClients(createCallerChannel);
        MixedClientRegistration.EnableIfBoth(builder.Services,
            builder.Configuration.GetSection("Kaleido:Targets").Get<KaleidoDirectServiceTarget[]>() ?? []);
        return builder;
    }

    private static void RequireUnregisteredFactories(IKaleidoBuilder builder)
    {
        foreach (var contract in new[] { typeof(IKaleidoProcessorClientFactory), typeof(IKaleidoQueryableClientFactory) })
        {
            var existing = builder.Services.Where(service => service.ServiceType == contract && service.ServiceKey is null).ToArray();
            var http = builder.Services.FirstOrDefault(service => service.ServiceType == contract && Equals(service.ServiceKey, "http"));
            if (existing.Length > 1 || (existing.Length == 1 && (http is null
                || existing[0].ImplementationType != http.KeyedImplementationType)))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                    "Only a registered HTTP direct client may be composed with gRPC clients.");
            }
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

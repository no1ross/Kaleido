using Grpc.Net.Client;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Grpc.Client;

/// <summary>Explicit central Registry gRPC client registration, separate from direct-target discovery.</summary>
public static class RegistryGrpcCentralClientServiceCollectionExtensions
{
    /// <summary>Registers typed central gRPC calls without starting publication or hydration.</summary>
    /// <param name="builder">The configured service builder with a trusted <c>Kaleido:BaseUrl</c>.</param>
    /// <param name="createChannel">Builds a host-owned channel for that approved origin without a built-in authorization value; per-call credentials come from the registered provider.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryGrpcClient(this IKaleidoBuilder builder, Func<Uri, GrpcChannel> createChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createChannel);
        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryClient)
            || service.ServiceType == typeof(KaleidoGrpcTargetCache)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "The central Registry client must explicitly choose only one transport and cannot share a direct gRPC resolver.");
        }

        var configured = builder.Configuration["Kaleido:BaseUrl"];
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var origin)
            || origin.Scheme is not ("http" or "https") || origin.UserInfo.Length > 0
            || !string.Equals(origin.AbsolutePath, "/", StringComparison.Ordinal)
            || origin.Query.Length > 0 || origin.Fragment.Length > 0)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Kaleido:BaseUrl must be the approved central HTTP(S) origin without credentials or a path.");
        }

        builder.AddGrpcClientCredentials().AddGrpcClientResilience();
        builder.Services.TryAddSingleton(new RegistryGrpcGatewayOrigin(origin));
        builder.Services.TryAddSingleton(new RegistryGrpcClientTransportMarker());
        builder.Services.AddKeyedSingleton<GrpcChannel>(RegistryGrpcClientNames.ChannelKey,
            (services, key) => KaleidoGrpcChannelPool.Verify(createChannel(origin), origin));
        builder.Services.TryAddScoped<IKaleidoRegistryClient, KaleidoGrpcRegistryClient>();
        return builder;
    }

    /// <summary>Opts into central gRPC publication and hydration on the configured gateway only.</summary>
    /// <param name="builder">The service host builder.</param>
    /// <param name="createChannel">Builds a channel for the configured, approved central origin.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryGrpcParticipation(this IKaleidoBuilder builder, Func<Uri, GrpcChannel> createChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver)
            && !builder.Services.Any(item => item.ServiceType == typeof(ICentralRegistrySource))))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Direct and central Registry participation cannot be selected in one host.");
        }

        return builder.AddRegistryClient().AddRegistryGrpcClient(createChannel);
    }
}

internal sealed record RegistryGrpcGatewayOrigin(Uri Origin);

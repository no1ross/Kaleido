using Grpc.Net.Client;
using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Grpc.Client;

/// <summary>Registers explicit gRPC direct-target discovery without starting central Registry participation.</summary>
public static class RegistryGrpcClientServiceCollectionExtensions
{
    /// <summary>Uses only the configured gRPC transport for pinned local Registry reads.</summary>
    /// <param name="builder">The configured service builder.</param>
    /// <param name="createChannel">Creates a host-authenticated gRPC channel for the exact approved origin provided to it; the SDK owns and disposes each returned channel.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddLocalRegistryGrpcClient(this IKaleidoBuilder builder, Func<Uri, GrpcChannel> createChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createChannel);
        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver)
            || service.ServiceType == typeof(ICentralRegistrySource)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "A Registry client must explicitly choose one transport and either direct or central discovery.");
        }

        var configured = builder.Configuration.GetSection("Kaleido:Targets").Get<KaleidoDirectServiceTarget[]>() ?? [];
        if (configured.Length > 128)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A direct gRPC Registry client supports no more than 128 explicitly configured service versions.");
        }

        builder.AddGrpcClientResilience();
        builder.Services.TryAddSingleton(new RegistryGrpcClientTransportMarker());
        builder.Services.TryAddSingleton(new KaleidoDirectTargets(configured));
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<IKaleidoTransportSelector, KaleidoTransportSelector>();
        builder.Services.TryAddSingleton(new RegistryGrpcChannelFactory(createChannel));
        builder.Services.TryAddSingleton<KaleidoGrpcTargetCache>();
        builder.Services.AddScoped<IKaleidoRegistryTargetResolver, KaleidoLocalRegistryGrpcTargetResolver>();
        return builder;
    }
}

internal sealed record RegistryGrpcChannelFactory(Func<Uri, GrpcChannel> Create);

internal sealed record RegistryGrpcClientTransportMarker;

using Grpc.Net.Client;
using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Grpc.Client;

/// <summary>Registers the shared gRPC caller/service credential boundary without installing a capability client.</summary>
public static class KaleidoGrpcClientServiceCollectionExtensions
{
    /// <summary>Installs scoped credential stamping after the host registers its credential provider.</summary>
    /// <param name="builder">The service host builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcClientCredentials(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Services.Any(service => service.ServiceType == typeof(IKaleidoGrpcCredentials)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Register an IKaleidoGrpcCredentials provider before adding a gRPC client.");
        }

        builder.Services.TryAddScoped<IKaleidoGrpcCredentialStamper, KaleidoGrpcCredentialStamper>();
        return builder;
    }

    /// <summary>Registers a bounded same-protocol gRPC resilience pipeline for approved destinations.</summary>
    /// <param name="builder">The service host builder.</param>
    /// <param name="options">Optional settings, overridden by the configured gRPC resilience section.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcClientResilience(this IKaleidoBuilder builder, KaleidoGrpcResilienceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var existing = builder.Services.FirstOrDefault(service => service.ServiceType == typeof(KaleidoGrpcResilienceOptions));
        if (existing is not null && options is null)
        {
            return builder;
        }

        var effective = builder.Configuration.GetSection("Kaleido:Grpc:Resilience")
            .BindOver(options ?? new KaleidoGrpcResilienceOptions(), ConfigurationErrorCodes.InvalidOptions);
        ((IKaleidoOptions)effective).Validate();
        if (existing is not null)
        {
            if (!Equals(existing.ImplementationInstance, effective))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "Conflicting gRPC resilience settings are already registered.");
            }

            return builder;
        }

        builder.Services.AddSingleton(effective);
        builder.Services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.TryAddSingleton<IKaleidoGrpcResilience, KaleidoGrpcResilience>();
        return builder;
    }

    /// <summary>Registers one host-owned, reusable gRPC channel pool for an explicit client purpose.</summary>
    /// <param name="builder">The service host builder.</param>
    /// <param name="purpose">The distinct client purpose, such as <c>process</c> or <c>queryable</c>.</param>
    /// <param name="createChannel">The host factory for an approved origin; it owns destination and TLS configuration.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcChannelPool(this IKaleidoBuilder builder, string purpose, Func<Uri, GrpcChannel> createChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createChannel);
        if (string.IsNullOrWhiteSpace(purpose))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A gRPC channel pool requires a non-blank purpose.");
        }

        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoGrpcChannelPool)
            && string.Equals(service.ServiceKey as string, purpose, StringComparison.Ordinal)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                $"A gRPC channel pool is already registered for purpose '{purpose}'.");
        }

        builder.Services.AddKeyedSingleton<IKaleidoGrpcChannelPool>(purpose,
            (_, _) => new KaleidoGrpcChannelPool(createChannel));
        return builder;
    }
}

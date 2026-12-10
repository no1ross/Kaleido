using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Grpc.Server;
using Kaleido.Registry.Grpc;
using Kaleido.Registry.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Control.Grpc.Server;

/// <summary>Installs the central Registry V1 gRPC listener and its transport publication validator.</summary>
public static class RegistryControlGrpcServerServiceCollectionExtensions
{
    /// <summary>Registers real control-plane RPCs after the authority and its store have been configured.</summary>
    /// <param name="builder">The central Registry host builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddCentralRegistryGrpcServer(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Services.Any(service => service.ServiceType == typeof(KaleidoRegistryOptions)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddControlRegistry() before AddCentralRegistryGrpcServer().");
        }

        builder.AddGrpcRegistryPublicationValidation().AddGrpcServerAuthorization().AddGrpcCorrelation();
        builder.Services.AddGrpc();
        builder.Services.AddAuthorization();
        builder.Services.TryAddSingleton<IRegistryV1ProtoMapper, RegistryV1ProtoMapper>();
        builder.Services.TryAddScoped<IRegistryCallerAccessEvaluator, ControlRegistryGrpcAccessEvaluator>();
        return builder;
    }
}

using Kaleido.Exceptions;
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
}

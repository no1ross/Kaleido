using Kaleido.Registry.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Control.Grpc.Server;

/// <summary>Installs gRPC publication validation on a central Registry authority.</summary>
public static class GrpcRegistryPublicationServiceCollectionExtensions
{
    /// <summary>Validates published gRPC service and method bindings without choosing an authority listener.</summary>
    /// <param name="builder">A Registry authority builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcRegistryPublicationValidation(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRegistryTransportPublicationValidator, GrpcRegistryPublicationValidator>());
        return builder;
    }
}

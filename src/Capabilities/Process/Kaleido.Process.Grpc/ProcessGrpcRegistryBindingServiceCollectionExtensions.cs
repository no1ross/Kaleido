using Kaleido.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Process.Grpc;

/// <summary>Opt-in Process gRPC operation bindings for local Registry publication.</summary>
public static class ProcessGrpcRegistryBindingServiceCollectionExtensions
{
    /// <summary>Contributes gRPC execute bindings when this host maps the matching Process RPC.</summary>
    /// <param name="builder">The host builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddProcessGrpcBindings(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IProcessV1BindingContributor, ProcessGrpcRegistryBindingContributor>());
        return builder;
    }
}

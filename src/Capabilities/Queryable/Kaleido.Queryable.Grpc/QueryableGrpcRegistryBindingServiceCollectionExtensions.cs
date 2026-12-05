using Kaleido.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Queryable.Grpc;

/// <summary>Opt-in Queryable gRPC operation bindings for local Registry publication.</summary>
public static class QueryableGrpcRegistryBindingServiceCollectionExtensions
{
    /// <summary>Contributes gRPC source and view bindings when this host maps the matching query RPC.</summary>
    /// <param name="builder">The host builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddQueryableGrpcBindings(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueryableV1BindingContributor, QueryableGrpcRegistryBindingContributor>());
        return builder;
    }
}

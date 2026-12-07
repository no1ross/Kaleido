using Kaleido.Grpc;
using Kaleido.Grpc.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Queryable.Grpc.Server;

/// <summary>Explicitly installs the Queryable gRPC server on a host with the neutral runtime.</summary>
public static class QueryableGrpcServerServiceCollectionExtensions
{
    /// <summary>Registers real source/view RPCs and contributes their gRPC operation bindings to the local Registry.</summary>
    /// <param name="builder">The configured service host.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddQueryableGrpcServer(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Services.Any(service => service.ServiceType == typeof(IQueryableService))
            || !builder.Services.Any(service => service.ServiceType == typeof(KaleidoServerOptions)))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                "Call AddServer() and AddQueryable() before AddQueryableGrpcServer().");
        }

        builder.AddQueryableGrpcBindings().AddGrpcCorrelation().AddGrpcServerAuthorization();
        builder.Services.AddGrpc();
        builder.Services.AddAuthorization();
        builder.Services.TryAddScoped<IQueryableGrpcRequestMapper, QueryableGrpcRequestMapper>();
        return builder;
    }
}

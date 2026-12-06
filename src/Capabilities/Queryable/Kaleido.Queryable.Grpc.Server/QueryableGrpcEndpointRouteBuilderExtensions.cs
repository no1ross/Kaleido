using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Server;

/// <summary>Maps only the explicitly installed Queryable protobuf endpoint on its host.</summary>
public static class QueryableGrpcEndpointRouteBuilderExtensions
{
    /// <summary>Maps Queryable source/view calls over gRPC without installing HTTP endpoints or a central Registry.</summary>
    /// <param name="endpoints">The service host's endpoint route builder.</param>
    /// <returns>The mapped gRPC endpoint.</returns>
    public static IEndpointConventionBuilder MapQueryableGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var services = endpoints.ServiceProvider.GetService<IServiceProviderIsService>();
        if (services?.IsService(typeof(IQueryableService)) != true
            || services.IsService(typeof(IQueryableGrpcRequestMapper)) != true)
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                "Call AddQueryable() and AddQueryableGrpcServer() before mapping Queryable gRPC.");
        }

        return endpoints.MapGrpcService<KaleidoQueryableGrpcService>();
    }
}

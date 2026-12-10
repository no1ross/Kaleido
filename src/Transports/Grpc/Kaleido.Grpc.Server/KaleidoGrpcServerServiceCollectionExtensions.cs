using Kaleido.Grpc.Server.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Grpc.Server;

/// <summary>Registers shared ASP.NET authorization for Kaleido gRPC server adapters.</summary>
public static class KaleidoGrpcServerServiceCollectionExtensions
{
    /// <summary>
    /// Adds the scoped capability authorization gate and ASP.NET authorization services.
    /// The host owns authentication and each capability adapter supplies its caller principal.
    /// </summary>
    /// <param name="builder">The Kaleido builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static IKaleidoBuilder AddGrpcServerAuthorization(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddAuthorization();
        builder.Services.TryAddScoped<IKaleidoGrpcAuthorizer, KaleidoGrpcAuthorizer>();
        return builder;
    }
}

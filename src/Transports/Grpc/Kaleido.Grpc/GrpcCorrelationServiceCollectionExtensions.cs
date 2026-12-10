using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Grpc;

/// <summary>Registers the shared scoped gRPC correlation mapper without altering unrelated host endpoints.</summary>
public static class GrpcCorrelationServiceCollectionExtensions
{
    /// <summary>Installs gRPC metadata conversion for an explicitly configured capability client or server.</summary>
    /// <param name="builder">The service builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcCorrelation(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddScoped<IKaleidoGrpcCorrelation, KaleidoGrpcCorrelation>();
        return builder;
    }
}

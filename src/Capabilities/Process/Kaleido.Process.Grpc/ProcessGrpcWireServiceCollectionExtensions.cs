using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Process.Grpc;

/// <summary>Installs the capability-owned Process V1 protobuf projection for real Process adapters.</summary>
public static class ProcessGrpcWireServiceCollectionExtensions
{
    /// <summary>Registers one mapper for Process gRPC execution, state reads and clients without adding a server endpoint.</summary>
    /// <param name="builder">The host's Kaleido service builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddProcessGrpcWire(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<IProcessV1ProtoMapper, ProcessV1ProtoMapper>();
        return builder;
    }
}

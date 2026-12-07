using Kaleido.Grpc;
using Kaleido.Grpc.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Process.Grpc.Server;

/// <summary>Installs explicit Process gRPC execution and state RPCs without an HTTP or central Registry dependency.</summary>
public static class ProcessGrpcServerServiceCollectionExtensions
{
    /// <summary>Registers real Process RPCs and their operation bindings over the already installed neutral runtime.</summary>
    /// <param name="builder">The service host builder.</param>
    /// <param name="options">Code-supplied Process gRPC settings; host configuration overrides them.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddProcessGrpcServer(this IKaleidoBuilder builder, KaleidoProcessGrpcOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!builder.Services.Any(service => service.ServiceType == typeof(IProcessorRuntime))
            || !builder.Services.Any(service => service.ServiceType == typeof(KaleidoServerOptions)))
        {
            throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                "Call AddServer() and AddProcess() before installing the Process gRPC server.");
        }

        builder.AddProcessGrpcBindings().AddProcessGrpcWire().AddGrpcCorrelation().AddGrpcServerAuthorization();
        builder.Services.AddSingleton(builder.BindOptions(options));
        builder.Services.AddGrpc();
        builder.Services.AddAuthorization();
        builder.Services.TryAddScoped<IProcessGrpcInputMapper, ProcessGrpcInputMapper>();
        builder.Services.TryAddScoped<IProcessGrpcAccess, ProcessGrpcAccess>();
        builder.Services.TryAddScoped<IProcessGrpcIdempotency, ProcessGrpcIdempotency>();
        return builder;
    }
}

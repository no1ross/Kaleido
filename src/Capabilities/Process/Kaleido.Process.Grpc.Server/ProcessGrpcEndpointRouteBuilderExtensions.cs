using Kaleido.Process.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Server;

/// <summary>Maps only Process gRPC execution and state methods on an explicitly configured capability host.</summary>
public static class ProcessGrpcEndpointRouteBuilderExtensions
{
    /// <summary>Maps the typed Process protobuf service after choosing durable stores.</summary>
    /// <param name="endpoints">The service host's endpoints.</param>
    /// <returns>The mapped Process gRPC endpoint.</returns>
    public static IEndpointConventionBuilder MapProcessGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var services = endpoints.ServiceProvider.GetService<IServiceProviderIsService>();
        if (services?.IsService(typeof(IProcessorRuntime)) != true
            || services.IsService(typeof(IProcessV1ProtoMapper)) != true)
        {
            throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                "Call AddProcess() and AddProcessGrpcServer() before mapping Process gRPC.");
        }

        if (services.IsService(typeof(IProcessContextStore)) != true
            || services.IsService(typeof(IProcessIdempotencyStore)) != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.StoresNotChosen,
                "Process gRPC requires explicit state, idempotency and outbox store choices before mapping.");
        }

        return endpoints.MapGrpcService<KaleidoProcessGrpcService>();
    }
}

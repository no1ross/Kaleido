using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Grpc.Server;

internal sealed class GrpcRegistryRouteContributor : IRegistryV1RouteContributor
{
    public TransportRouteDefinition? Route(ServiceDefinition service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var bindings = service.Processes.SelectMany(process => process.Bindings
                .Concat(process.Steps.SelectMany(step => step.Bindings)))
            .Concat(service.Queryables.SelectMany(queryable => queryable.Bindings
                .Concat(queryable.Views.SelectMany(view => view.Bindings))));
        return bindings.Any(binding => string.Equals(binding.Transport, "grpc", StringComparison.OrdinalIgnoreCase))
            ? new TransportRouteDefinition { Transport = "grpc" }
            : null;
    }
}

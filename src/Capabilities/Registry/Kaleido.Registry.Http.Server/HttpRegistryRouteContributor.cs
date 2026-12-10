using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Http.Server;

internal sealed class HttpRegistryRouteContributor : IRegistryV1RouteContributor
{
    public TransportRouteDefinition? Route(ServiceDefinition service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var hasHttp = service.Processes.Any(process => process.Bindings.Any(IsHttp) ||
                process.Steps.Any(step => step.Bindings.Any(IsHttp))) ||
            service.Queryables.Any(queryable => queryable.Bindings.Any(IsHttp) ||
                queryable.Views.Any(view => view.Bindings.Any(IsHttp)));
        return hasHttp ? new TransportRouteDefinition
        {
            Transport = "http",
            Http = new HttpRouteDefinition { BasePath = "/" },
        } : null;
    }

    private static bool IsHttp(BindingDefinition binding) =>
        string.Equals(binding.Transport, "http", StringComparison.OrdinalIgnoreCase) && binding.Http is not null && binding.Grpc is null;
}

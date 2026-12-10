using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal interface IRegistryV1RouteContributor
{
    TransportRouteDefinition? Route(ServiceDefinition service);
}

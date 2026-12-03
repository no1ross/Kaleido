using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Server;

internal interface IRegistryTransportPublicationValidator
{
    string Transport { get; }

    TransportRouteDefinition? DefaultRoute(RegistryRegistration registration);

    string? Validate(RegistryRegistration registration, TransportRouteDefinition route);
}

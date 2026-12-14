using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Server;

internal interface IRegistryTransportPublicationValidator
{
    string? Validate(RegistryRegistration registration);
}

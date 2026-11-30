namespace Kaleido.Registry.Server;

internal interface IRegistryTransportPublicationValidator
{
    string Transport { get; }

    RegistryTransportRoute? DefaultRoute(RegistryInstanceRegistration registration);

    string? Validate(RegistryInstanceRegistration registration, RegistryTransportRoute route);
}

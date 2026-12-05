using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal interface IRegistryV1DefinitionSource
{
    ServiceDefinition Service();
}

internal sealed class KaleidoLocalRegistry(
    IEnumerable<IKaleidoV1LocalCapabilities> capabilities,
    IEnumerable<IProcessV1BindingContributor> processBindings,
    IEnumerable<IQueryableV1BindingContributor> queryableBindings,
    KaleidoServiceOptions service,
    IRegistryV1DefinitionValidator validator) : IRegistryV1DefinitionSource
{
    private readonly ServiceDefinition _service = Build(capabilities, processBindings, queryableBindings, service, validator);

    public ServiceDefinition Service() => _service;

    private static ServiceDefinition Build(
        IEnumerable<IKaleidoV1LocalCapabilities> capabilities,
        IEnumerable<IProcessV1BindingContributor> processBindings,
        IEnumerable<IQueryableV1BindingContributor> queryableBindings,
        KaleidoServiceOptions service,
        IRegistryV1DefinitionValidator validator)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(processBindings);
        ArgumentNullException.ThrowIfNull(queryableBindings);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(validator);

        var contributions = capabilities.ToArray();
        var processOverlays = processBindings.ToArray();
        var queryableOverlays = queryableBindings.ToArray();
        var processes = contributions.SelectMany(contributor => contributor.Processes())
            .Select(process => processOverlays.Aggregate(process, (definition, overlay) => overlay.Bind(definition))).ToArray();
        var queryables = contributions.SelectMany(contributor => contributor.Queryables())
            .Select(queryable => queryableOverlays.Aggregate(queryable, (definition, overlay) => overlay.Bind(definition))).ToArray();
        var definition = new ServiceDefinition
        {
            Id = new ServiceReference { Name = service.ServiceName, Version = service.ServiceVersion },
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Processes = Array.AsReadOnly(processes),
            Queryables = Array.AsReadOnly(queryables),
        };
        validator.Validate(definition);
        return definition;
    }
}

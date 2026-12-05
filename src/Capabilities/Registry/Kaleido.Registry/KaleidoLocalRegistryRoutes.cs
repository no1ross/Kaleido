using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Registry;

internal interface IRegistryV1RouteSource
{
    RouteDefinition Route();
}

internal sealed class KaleidoLocalRegistryRoutes(
    IRegistryV1DefinitionSource definitions,
    IEnumerable<IRegistryV1RouteContributor> contributors) : IRegistryV1RouteSource
{
    private readonly Lazy<RouteDefinition> _route = new(() => Build(definitions.Service(), contributors));

    public RouteDefinition Route() => _route.Value;

    private static RouteDefinition Build(ServiceDefinition service, IEnumerable<IRegistryV1RouteContributor> contributors)
    {
        var transports = contributors.Select(contributor => contributor.Route(service)).OfType<TransportRouteDefinition>().ToArray();
        var published = service.Processes.SelectMany(process => process.Bindings
                .Concat(process.Steps.SelectMany(step => step.Bindings)))
            .Concat(service.Queryables.SelectMany(queryable => queryable.Bindings
                .Concat(queryable.Views.SelectMany(view => view.Bindings))))
            .Select(binding => binding.Transport).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (transports.Any(transport => string.IsNullOrWhiteSpace(transport.Transport) ||
                !names.Add(transport.Transport) || !published.Contains(transport.Transport)))
        {
            throw new KaleidoConfigurationException(RegistryErrorCodes.InvalidRegistration,
                "A local Registry transport route must be unique and have a matching published capability binding.");
        }

        return new RouteDefinition { Service = service.Id, Transports = transports };
    }
}

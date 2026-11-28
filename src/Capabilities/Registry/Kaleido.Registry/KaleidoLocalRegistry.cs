using Kaleido.Exceptions;

namespace Kaleido.Registry;

internal sealed class KaleidoLocalRegistry(
    IEnumerable<IKaleidoLocalCapabilities> capabilities,
    IEnumerable<IProcessRegistryBindingContributor> processBindings,
    IEnumerable<IQueryableRegistryBindingContributor> queryableBindings,
    KaleidoServiceOptions service)
{
    private readonly KaleidoRegistry _catalog = Combine(capabilities, processBindings, queryableBindings, service);

    public KaleidoRegistry Capabilities() => _catalog;

    private static KaleidoRegistry Combine(
        IEnumerable<IKaleidoLocalCapabilities> capabilities,
        IEnumerable<IProcessRegistryBindingContributor> processBindings,
        IEnumerable<IQueryableRegistryBindingContributor> queryableBindings,
        KaleidoServiceOptions service)
    {
        var local = capabilities.Select(x => x.Capabilities()).ToArray();
        IReadOnlyCollection<ProcessRegistryItem> processes = [.. local.SelectMany(x => x.Processes)];
        IReadOnlyCollection<QueryableRegistryItem> queryables = [.. local.SelectMany(x => x.Queryables)];
        foreach (var contributor in processBindings)
        {
            processes = [.. processes.Select(item => contributor.Bind(item, service))];
        }

        foreach (var contributor in queryableBindings)
        {
            queryables = [.. queryables.Select(item => contributor.Bind(item, service))];
        }

        bool Foreign(string name, string? version) =>
            !string.Equals(name, service.ServiceName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(version, service.ServiceVersion, StringComparison.Ordinal);
        if (processes.Any(item => Foreign(item.ServiceName, item.ServiceVersion))
            || queryables.Any(item => Foreign(item.ServiceName, item.ServiceVersion)))
        {
            throw new KaleidoConfigurationException(RegistryErrorCodes.InvalidRegistration,
                "A local capability must belong to the host's configured service and version.");
        }

        return new KaleidoRegistry { Processes = processes, Queryables = queryables };
    }
}

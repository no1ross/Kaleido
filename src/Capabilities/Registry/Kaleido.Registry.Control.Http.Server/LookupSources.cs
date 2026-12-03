using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Control.Http.Server;

// Resolve pinned lookups against the full central view, not only the publisher's own service.
internal sealed class LookupSources(IReadOnlyList<ServiceDefinition> known)
{
    public Task<(ServiceReference Service, QueryableDefinition Queryable)?> FindAsync(LookupSourceDefinition lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var service in known)
        {
            if (!string.Equals(service.Id.Name, lookup.Service.Name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(service.Id.Version, lookup.Service.Version, StringComparison.Ordinal))
            {
                continue;
            }

            var queryable = service.Queryables.FirstOrDefault(q => string.Equals(q.Id, lookup.Queryable, StringComparison.OrdinalIgnoreCase));
            if (queryable is not null)
            {
                return Task.FromResult<(ServiceReference, QueryableDefinition)?>((service.Id, queryable));
            }
        }

        return Task.FromResult<(ServiceReference, QueryableDefinition)?>(null);
    }
}

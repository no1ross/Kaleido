namespace Kaleido.Registry.Control.Http.Server;

// The query sources a step's lookup may name (#524), found in the central registry's full copy.
internal sealed class LookupSources(IReadOnlyCollection<QueryableRegistryItem> known)
{
    public Task<QueryableRegistryItem?> FindAsync(ProcessFieldLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Find(known, lookup));
    }

    private static QueryableRegistryItem? Find(IReadOnlyCollection<QueryableRegistryItem> queryables, ProcessFieldLookup lookup) =>
        queryables.FirstOrDefault(x =>
            string.Equals(x.ServiceName, lookup.ServiceName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.ServiceVersion, lookup.ServiceVersion, StringComparison.Ordinal) &&
            string.Equals(x.Name, lookup.Source, StringComparison.OrdinalIgnoreCase));
}

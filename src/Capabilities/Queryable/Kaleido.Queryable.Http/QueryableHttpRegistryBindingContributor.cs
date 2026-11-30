using Kaleido.Registry;

namespace Kaleido.Queryable.Http;

internal sealed class QueryableHttpRegistryBindingContributor : IQueryableRegistryBindingContributor
{
    public QueryableRegistryItem Bind(QueryableRegistryItem item, KaleidoServiceOptions service)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(service);

        var sourceName = item.Name.ToLowerInvariant();
        return item with
        {
            Bindings = item.Bindings with
            {
                Http = [new RegistryHttpOperation
                {
                    Operation = "query",
                    Method = "POST",
                    Path = QueryableContractUrls.QuerySourceQuery(sourceName),
                }],
            },
            Views = [.. item.Views.Select(view => view with
            {
                Bindings = view.Bindings with
                {
                    Http = [new RegistryHttpOperation
                    {
                        Operation = "query",
                        Method = "POST",
                        Path = QueryableContractUrls.QueryViewQuery(sourceName, view.Name.ToLowerInvariant()),
                    }],
                },
            })],
        };
    }
}

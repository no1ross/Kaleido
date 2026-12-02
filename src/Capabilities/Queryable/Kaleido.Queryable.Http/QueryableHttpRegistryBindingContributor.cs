using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry;

namespace Kaleido.Queryable.Http;

internal sealed class QueryableHttpRegistryBindingContributor : IQueryableV1BindingContributor
{
    public QueryableDefinition Bind(QueryableDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var sourceName = definition.Id.ToLowerInvariant();
        return definition with
        {
            Bindings = [.. definition.Bindings, new BindingDefinition
            {
                Transport = "http",
                Operation = "query",
                Http = new HttpBindingDefinition { Method = "POST", Path = QueryableContractUrls.QuerySourceQuery(sourceName) },
            }],
            Views = [.. definition.Views.Select(view => view with
            {
                Bindings = [.. view.Bindings, new BindingDefinition
                {
                    Transport = "http",
                    Operation = "query",
                    Http = new HttpBindingDefinition
                    {
                        Method = "POST",
                        Path = QueryableContractUrls.QueryViewQuery(sourceName, view.Id.ToLowerInvariant()),
                    },
                }],
            })],
        };
    }
}

using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Registry;

namespace Kaleido.Queryable.Grpc;

internal sealed class QueryableGrpcRegistryBindingContributor : IQueryableV1BindingContributor
{
    private static readonly GrpcBindingDefinition Query = new()
    {
        Service = KaleidoQueryable.Descriptor.FullName,
        Method = KaleidoQueryable.Descriptor.Methods.Single(method => string.Equals(method.Name, "Query", StringComparison.Ordinal)).Name,
    };

    public QueryableDefinition Bind(QueryableDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        static BindingDefinition Binding() => new()
        {
            Transport = "grpc",
            Operation = "query",
            Grpc = Query,
        };
        return definition with
        {
            Bindings = [.. definition.Bindings, Binding()],
            Views = [.. definition.Views.Select(view => view with
            {
                Bindings = [.. view.Bindings, Binding()],
            })],
        };
    }
}

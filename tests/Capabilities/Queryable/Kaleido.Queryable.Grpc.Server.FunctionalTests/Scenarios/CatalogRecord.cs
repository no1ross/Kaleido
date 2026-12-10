namespace Kaleido.Queryable.Grpc.Server.FunctionalTests.Scenarios;

public sealed record CatalogRecord : IQueryContext
{
    [Filterable(FilterOperator.Equals)]
    public string Name { get; init; } = string.Empty;

    [Filterable(FilterOperator.GreaterThan)]
    [Sortable]
    public int Count { get; init; }
}

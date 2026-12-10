namespace Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios;

public sealed record CatalogRecord : IQueryContext
{
    public string Name { get; init; } = string.Empty;
}

[QuerySource(DisplayName = "Catalog", Description = "Query a dual-transport hosted catalog")]
[KaleidoAuthorization(Roles = "reader")]
public sealed class CatalogSource : IQuerySource<CatalogRecord>
{
    public IQueryable<CatalogRecord> CreateQuery(QueryExecutionContext executionContext) =>
        new[] { new CatalogRecord { Name = "one" } }.AsQueryable();
}

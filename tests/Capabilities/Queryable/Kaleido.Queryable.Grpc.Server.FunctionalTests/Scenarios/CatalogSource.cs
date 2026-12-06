namespace Kaleido.Queryable.Grpc.Server.FunctionalTests.Scenarios;

[QuerySource(DisplayName = "Catalog", Description = "Read a local test catalog")]
[KaleidoAuthorization(Roles = "reader")]
public sealed class CatalogSource : IQuerySource<CatalogRecord>
{
    public IQueryable<CatalogRecord> CreateQuery(QueryExecutionContext executionContext) =>
        new[] { new CatalogRecord { Name = "one", Count = 1 }, new CatalogRecord { Name = "two", Count = 2 } }.AsQueryable();
}

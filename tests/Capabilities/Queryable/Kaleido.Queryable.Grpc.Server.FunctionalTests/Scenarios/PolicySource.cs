namespace Kaleido.Queryable.Grpc.Server.FunctionalTests.Scenarios;

[QuerySource(DisplayName = "Policy source", Description = "Unavailable policy must fail closed")]
[KaleidoAuthorization(Policy = "missing-query-policy")]
public sealed class PolicySource : IQuerySource<CatalogRecord>
{
    public IQueryable<CatalogRecord> CreateQuery(QueryExecutionContext executionContext) =>
        new[] { new CatalogRecord { Name = "private", Count = 1 } }.AsQueryable();
}

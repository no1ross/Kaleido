namespace Kaleido.Registry.Grpc.Server.FunctionalTests.Scenarios;

public sealed record CatalogRecord : IQueryContext
{
    public string Name { get; init; } = string.Empty;
}

[QuerySource(DisplayName = "Catalog", Description = "Local caller-filtered gRPC discovery test")]
[KaleidoAuthorization(Roles = "reader")]
public sealed class CatalogSource : IQuerySource<CatalogRecord>
{
    public IQueryable<CatalogRecord> CreateQuery(QueryExecutionContext executionContext) =>
        new[] { new CatalogRecord { Name = "one" } }.AsQueryable();
}

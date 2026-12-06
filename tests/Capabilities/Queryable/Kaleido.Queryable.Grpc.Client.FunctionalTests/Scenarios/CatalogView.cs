using System.ComponentModel.DataAnnotations;
using Kaleido.Registry;

namespace Kaleido.Queryable.Grpc.Client.FunctionalTests.Scenarios;

public sealed record CatalogViewParameters : IQueryParameters
{
    [Required]
    public string Category { get; init; } = string.Empty;
}

public sealed record CatalogViewRecord(string Name, int Count);

[QueryView(DisplayName = "Catalog view", Description = "Paged catalog", DefaultSortField = nameof(CatalogRecord.Count))]
[KaleidoAuthorization(Roles = "viewer")]
[Pageable(DefaultSize = 1, MaxSize = 2)]
public sealed class CatalogView : IQueryViewSource<CatalogSource, CatalogRecord, CatalogViewRecord, CatalogViewParameters>
{
    public IQueryable<CatalogViewRecord> CreateView(IQueryable<CatalogRecord> query, QueryExecutionContext executionContext) =>
        query.Select(row => new CatalogViewRecord(row.Name, row.Count));
}

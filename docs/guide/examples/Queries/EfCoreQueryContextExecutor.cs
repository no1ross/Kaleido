// snippet: queries-ef-core-imports
using Kaleido.Queryable.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
// end snippet

namespace Kaleido.Guide.Examples.Queries;

// snippet: queries-ef-core-executor
/// <summary>Uses EF Core's async operators for EF queries and LINQ for other sources in the same host.</summary>
public sealed class EfCoreQueryContextExecutor<TView> : IQueryContextExecutor<TView>
    where TView : class
{
    /// <inheritdoc />
    public Task<int> CountAsync(IQueryable<TView> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return query.Provider is IAsyncQueryProvider
            ? EntityFrameworkQueryableExtensions.CountAsync(query, cancellationToken)
            : Task.FromResult(query.Count());
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TView>> ToListAsync(IQueryable<TView> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return query.Provider is IAsyncQueryProvider
            ? await EntityFrameworkQueryableExtensions.ToListAsync(query, cancellationToken)
            : query.ToList();
    }

    /// <inheritdoc />
    public IQueryable<TView> ApplyPage(IQueryable<TView> query, int size, int offset) =>
        query.Skip(offset).Take(size);
}
// end snippet

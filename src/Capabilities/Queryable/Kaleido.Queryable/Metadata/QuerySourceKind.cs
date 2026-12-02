namespace Kaleido.Queryable.Metadata;

/// <summary>
/// The private execution shape of a query source, derived from its implemented interface.
/// </summary>
internal enum QuerySourceKind
{
    /// <summary>
    /// A local source (<see cref="IQuerySource{TQueryContext}"/> or
    /// <see cref="IQuerySourceAsync{TQueryContext}"/>): Kaleido applies search, filter, sort and
    /// paging in-process. It can be queried directly and through its views.
    /// </summary>
    Local,
    /// <summary>
    /// A delegated source (<see cref="IDelegatedQuerySource{TQueryContext,TResult,TParameters}"/>):
    /// the source executes the query downstream and returns its own mapped results. It has no views.
    /// </summary>
    Delegated,
}

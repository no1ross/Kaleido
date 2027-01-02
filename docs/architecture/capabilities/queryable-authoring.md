# Authoring Queryable sources and views

This is the consumer-side pattern for the [Queryable capability](queryable.md). The **source is the identity**; its query context describes how it is queried. The examples preserve the previously documented conventions while the broader #585 migration is underway; the [test/source analyzers](../../ANALYZERS.md) enforce the corresponding KAL rules.

```csharp
// The query context: how the source can be queried. A record with query rules, no identity.
public sealed record MemberQueryContext : IQueryContext
{
    [Key] public Guid MemberEnrollmentId { get; init; }

    [Searchable(Priority = 1, MatchMode = MatchMode.Exact)]
    [Sortable]
    public string MemberNumber { get; init; } = string.Empty;
}

// The source: the published capability. HTTP publishes /queryable/{source}/query locally.
[QuerySource(DisplayName = "Members", Description = "Member enrollments, searchable by member number and name.",
             DefaultSortField = nameof(MemberQueryContext.MemberNumber))]
[Pageable(DefaultSize = 25, MaxSize = 250)]
internal sealed class MemberQuerySource(MemberDbContext db) : IQuerySource<MemberQueryContext>
{
    public IQueryable<MemberQueryContext> CreateQuery(QueryExecutionContext ctx) =>
        db.MemberEnrollments.AsNoTracking().Select(e => new MemberQueryContext { /* ... */ });
}

// A view: a projection over one source, at /queryable/{source}/{view}/query locally.
[QueryView(DisplayName = "Member search", Description = "Searchable member results.",
           DefaultSortField = nameof(MemberQueryContext.MemberNumber))]
[Pageable(DefaultSize = 25, MaxSize = 250)]
internal sealed class MemberSearchView : IQueryViewSource<MemberQuerySource, MemberQueryContext, MemberSearchResult>
{
    public IQueryable<MemberSearchResult> CreateView(IQueryable<MemberQueryContext> query, QueryExecutionContext ctx) =>
        query.Select(x => new MemberSearchResult { /* ... */ });
}
```

The route comments illustrate the HTTP adapter; the source and view contracts themselves are transport-neutral. A source or view can declare `[KaleidoAuthorization]`; an undeclared source uses the optional `Kaleido:Queryable:DefaultAuthorization` rule ([configuration example](../../guide/examples/kaleido-settings.jsonc)), and a view without its own rule inherits its source's effective rule. Authorization enforcement belongs to the host/transport, not the query engine.

## Declaration rules

- **Interfaces identify; attributes describe.** Discovery is interface-only: each source needs `[QuerySource]` and each view needs `[QueryView]` (KAL2010); an attribute without its interface is not discovered (KAL2009); both need nonempty `DisplayName` and `Description` (KAL2002/2003).
- **Public names are type names.** A source's `Type.Name` is unique per service; a view's is unique per source.
- Query contexts implement `IQueryContext` and declare `[Filterable]`, `[Searchable]`, `[Sortable]` on their properties; those attributes on other types have no effect (KAL2011). A context may back several sources. Parameter records implement `IQueryParameters`; view/result records are plain output shapes. Attributes and DataAnnotations are startup authoring inputs for Registry V1 definitions; execution reads those definitions, not the annotations. A typed filter or sort names the exact V1 field ID (`memberNumber` for `MemberNumber`).
- A source's `[Pageable]` applies to its direct queries; a view's applies only to that view. Nothing is inherited. A pageable local source/view declares a sortable `DefaultSortField` (prefer a unique field), so an unsorted request has stable default ordering.
- Prefer `IQuerySource<T>` / `IQueryViewSource<…>` when the queryable is already available (in-memory, pre-fetched, deferred LINQ). Use async source/view interfaces when producing it requires async I/O. Never block inside a sync implementation with `.Result` or `.GetAwaiter().GetResult()`.
- A delegated source (`IDelegatedQuerySource<TQueryContext, TResult, TParameters>`) is a facade: Kaleido validates the consumer query against `TQueryContext`; the source translates it to a downstream query (including hidden internal criteria), calls a remote source/view using `query.ToApiBody()`, and maps its response. Paging/filtering/sorting occur downstream and `QueryResult` is returned unchanged. Delegated sources have no views; fulfillment kind is not published.

## Opt-in input item types

`[InputItem(InputItemType.Text)]` on a query-context property or source/view parameter publishes an optional `itemType` alongside its Registry V1 `ValueDefinition`. The attribute and enum are in `Kaleido.Registry`; unannotated properties are unchanged. This semantic hint helps an API consumer interpret an input but does not change filter/search capabilities, parameter validation or the returned result schema. Queryable has no published lookup source for inputs in this slice, so `[InputItem(InputItemType.Choice)]` is invalid here (KAL2023). The source still decides how a caller searches and which values it accepts.

## Provider-native async execution

On a full page, `IQueryContextExecutor<TView>` may need to count matches. The default supports every `IQueryable`: it enumerates `IAsyncEnumerable<T>` to count or calls LINQ `Count()` synchronously. An async provider should register its own executor so a count uses a server-side async operation. Measured on EF Core with SQLite and a full page of 50 (`tools/benchmarks`, #326):

| Rows | Default executor | Provider executor (`SELECT COUNT`) |
|---|---|---|
| 1,000 | 0.66 ms, 395 KB | 0.13 ms, 84 KB |
| 10,000 | 5.9 ms, 3.2 MB | 0.37 ms, 84 KB |
| 100,000 | 55.9 ms, 31.3 MB | 3.0 ms, 84 KB |

The default grows with matching rows; the provider executor does not. An executor shared by EF and non-EF sources must choose EF operators only when `query.Provider is IAsyncQueryProvider`; EF async methods throw for an in-memory view beside EF sources (#352). MongoDB can apply the same principle with `CountDocumentsAsync`/`ToListAsync`.

The copyable, compiled [EF Core executor recipe and open-generic host registration](../../guide/queries.md#counting-and-listing-on-your-database)
are maintained in the consumer guide. The framework uses `TryAdd` for its default, so a host's
registration wins before or after `AddQueryable()`. The guide tests run the recipe itself with EF
Core SQLite and in-memory LINQ; the Queryable implementation's independent integration suite is
`tests/Capabilities/Queryable/Kaleido.Queryable.FunctionalTests/EfCore/EfCoreQueryContextExecutorTests.cs`.

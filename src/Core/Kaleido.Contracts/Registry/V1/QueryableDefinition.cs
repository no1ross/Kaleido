namespace Kaleido.Contracts.Registry.V1;

/// <summary>One published query source and the source-specific queries or views it offers.</summary>
public sealed record QueryableDefinition
{
    /// <summary>The stable ID by which a service version and lookups refer to this queryable.</summary>
    public required string Id { get; init; }

    /// <summary>Optional name shown to a person instead of <see cref="Id"/>.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional explanation of the data this source offers and when to query it.</summary>
    public string? Description { get; init; }

    /// <summary>Optional human-readable provenance of the data, not a queryable or service ID.</summary>
    public string? DataSourceDescription { get; init; }

    /// <summary>Optional published access guidance for querying this source directly.</summary>
    /// <remarks>A view has its own effective <see cref="QueryableViewDefinition.Access"/>; the destination enforces access on every query.</remarks>
    public AccessDefinition? Access { get; init; }

    /// <summary>Query-context fields available for filtering, free-text searching or sorting.</summary>
    /// <remarks>These are queryable fields, not necessarily the properties of the records returned by <see cref="Result"/> or a view.</remarks>
    public IReadOnlyList<ValueDefinition> Fields { get; init; } = [];

    /// <summary>Named values accepted by a direct query of this source.</summary>
    /// <remarks>A view declares its own parameters rather than inheriting these.</remarks>
    public IReadOnlyList<ValueDefinition> Parameters { get; init; } = [];

    /// <summary>The described shape of records returned by a direct source query, when supplied.</summary>
    /// <remarks>Absence means no direct-result shape was described; inspect <see cref="Bindings"/> separately to determine which operations are published.</remarks>
    public QueryResultDefinition? Result { get; init; }

    /// <summary>Page limits and default ordering for direct queries, when paging is published.</summary>
    /// <remarks>Absent means paging is not advertised for direct queries. A view's paging is independent.</remarks>
    public PagingDefinition? Paging { get; init; }

    /// <summary>Named views of this source, each with its own parameters, result and paging.</summary>
    /// <remarks>An empty collection does not prevent direct queries when a direct binding exists.</remarks>
    public IReadOnlyList<QueryableViewDefinition> Views { get; init; } = [];

    /// <summary>Published operations for querying the source directly.</summary>
    /// <remarks>View operations belong to their individual views. A caller-filtered view may omit direct bindings when the caller cannot directly query the source.</remarks>
    public IReadOnlyList<BindingDefinition> Bindings { get; init; } = [];
}

/// <summary>A named query over a source that publishes its own output shape and access guidance.</summary>
public sealed record QueryableViewDefinition
{
    /// <summary>The stable view identifier within its parent queryable.</summary>
    public required string Id { get; init; }

    /// <summary>Optional label presented to a person instead of the view ID.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional explanation of the view's result and when it is useful.</summary>
    public string? Description { get; init; }

    /// <summary>The view's effective access guidance, whether declared directly or inherited by its publisher.</summary>
    /// <remarks>The source's direct-query access is not automatically a grant for this view; the destination enforces the effective rule.</remarks>
    public AccessDefinition? Access { get; init; }

    /// <summary>Named values this view accepts independently of source direct-query parameters.</summary>
    public IReadOnlyList<ValueDefinition> Parameters { get; init; } = [];

    /// <summary>The collection and item shape returned by this view.</summary>
    /// <remarks>The records' fields are distinct from the query-context fields used for search, filter and sort.</remarks>
    public required QueryResultDefinition Result { get; init; }

    /// <summary>The view's own page limits and default ordering, if it supports paging.</summary>
    /// <remarks>No page settings are inherited from the source; absence means paging is not advertised for this view.</remarks>
    public PagingDefinition? Paging { get; init; }

    /// <summary>The operations published for querying this view.</summary>
    /// <remarks>A consumer must use a published binding instead of inventing a path from the view ID.</remarks>
    public IReadOnlyList<BindingDefinition> Bindings { get; init; } = [];
}

/// <summary>Describes the shape of a query's results, not the results of one execution.</summary>
public sealed record QueryResultDefinition
{
    /// <summary>The result cardinality; current V1 Queryable results use <c>collection</c>.</summary>
    /// <remarks>A collection can have zero or one item, but it is not a distinct single-object query operation.</remarks>
    public required string Kind { get; init; }

    /// <summary>The kind and structure of each result in the collection.</summary>
    /// <remarks>An item may be a scalar or a structured value. Counts, offsets and the actual returned items belong to the runtime query response.</remarks>
    public required ValueSchema ItemSchema { get; init; }
}

/// <summary>The optional paging limits and default ordering of a source or view.</summary>
public sealed record PagingDefinition
{
    /// <summary>The positive page size used when a query asks for no size.</summary>
    /// <remarks>It must not exceed <see cref="MaximumPageSize"/>.</remarks>
    public required int DefaultPageSize { get; init; }

    /// <summary>The greatest positive page size a caller may request.</summary>
    public required int MaximumPageSize { get; init; }

    /// <summary>Sort keys applied in order when the request supplies none.</summary>
    /// <remarks>Empty means this Registry description does not supply a default sort. Sort fields refer to the source's query context.</remarks>
    public IReadOnlyList<SortDefinition> DefaultSort { get; init; } = [];
}

/// <summary>One query-context field in a default or requested sort order.</summary>
public sealed record SortDefinition
{
    /// <summary>The stable ID of a sortable query-context field.</summary>
    public required string Field { get; init; }

    /// <summary>The order for that field: <c>ascending</c> or <c>descending</c>.</summary>
    public required string Direction { get; init; }
}

/// <summary>Describes the operations a query-context field supports.</summary>
public sealed record FieldCapabilities
{
    /// <summary>Allowed filter comparisons, or absent when filtering is not published for this field.</summary>
    public FilterCapability? Filter { get; init; }

    /// <summary>Free-text matching settings, or absent when search is not published for this field.</summary>
    public SearchCapability? Search { get; init; }

    /// <summary>Permitted sort directions, or absent when sorting is not published for this field.</summary>
    public SortCapability? Sort { get; init; }
}

/// <summary>The filter comparisons a caller may apply to one query-context field.</summary>
public sealed record FilterCapability
{
    /// <summary>Stable operator tokens accepted for this field, not every operator the query language knows.</summary>
    /// <remarks>An empty list advertises no usable comparison; operators may also depend on the field's value kind.</remarks>
    public IReadOnlyList<string> Operators { get; init; } = [];
}

/// <summary>How a query-context field participates in free-text search.</summary>
public sealed record SearchCapability
{
    /// <summary>The field's search order relative to other searchable fields; lower values come first.</summary>
    /// <remarks>This is not a relevance score or a priority between different query sources.</remarks>
    public required int Priority { get; init; }

    /// <summary>How text is compared: <c>exact</c>, <c>startsWith</c>, <c>endsWith</c> or <c>contains</c>.</summary>
    /// <remarks>Matching is case-insensitive for text; a null field does not match search text.</remarks>
    public required string Match { get; init; }
}

/// <summary>Directions in which a query-context field may be sorted.</summary>
public sealed record SortCapability
{
    /// <summary>Advertised directions, each <c>ascending</c> or <c>descending</c>.</summary>
    /// <remarks>An empty list supplies no usable sort direction; the containing field's sort capability is absent when sorting is unsupported.</remarks>
    public IReadOnlyList<string> Directions { get; init; } = [];
}

using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Metadata;
using Kaleido.Queryable.Registry;

namespace Kaleido.Queryable.Query;

/// <summary>
/// <para>
/// Converts a validated QueryRequest into an optimized
/// provider-neutral CompiledQuery.
/// </para>
/// <para>
/// Compilation resolves field references, operators,
/// search modes, paging definitions, and named query
/// metadata into runtime structures suitable for execution.
/// </para>
/// <para>
/// The resulting compiled query may be reused across
/// multiple providers.
/// </para>
/// <para>This interface exists to separate validation from execution.</para>
/// </summary>
internal interface IQueryRequestCompiler
{
    /// <summary>
    /// Compiles a validated request against a source's V1 context fields and the paging of the
    /// selected direct source or independently declared view.
    /// </summary>
    CompiledQuery Compile(IQueryRequest request, QueryableDefinition source, QueryableViewDefinition? view, Type contextType);
}

internal sealed class QueryRequestCompiler(IQueryableV1Definitions definitions) : IQueryRequestCompiler
{
    public CompiledQuery Compile(IQueryRequest request, QueryableDefinition source, QueryableViewDefinition? view, Type contextType)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(contextType);

        var paging = view is null ? source.Paging : view.Paging;
        var size = request.Query?.Page?.Size ?? paging?.DefaultPageSize ?? 50;
        size = Math.Min(size, paging?.MaximumPageSize ?? int.MaxValue);
        var offset = request.Query?.Page?.Offset ?? 0;

        return new CompiledQuery(
            CompileFilter(request.Query?.Filter, source, contextType),
            CompileSearch(request.Query?.SearchText, source, contextType),
            CompileSort(request.Query?.Sort, source, paging, contextType),
            new CompiledPage(size, offset));
    }

    private CompiledFilterExpression? CompileFilter(QueryFilterNode? node, QueryableDefinition source, Type contextType)
    {
        if (node is null)
        {
            return null;
        }

        if (node.Condition is not null && node.Group is not null)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterNode,
                "Filter node cannot specify both Condition and Group.");
        }

        if (node.Condition is { } condition)
        {
            return new CompiledFilterCondition(Bind(source, contextType, condition.Field), condition.Operator, condition.Values);
        }

        if (node.Group is { } group)
        {
            return new CompiledFilterGroup(group.Operator,
                [.. group.Filters.Select(child => CompileFilter(child, source, contextType)).OfType<CompiledFilterExpression>()]);
        }

        throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterNode,
            "Filter node must specify either Condition or Group.");
    }

    private CompiledSearch? CompileSearch(string? searchText, QueryableDefinition source, Type contextType)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return null;
        }

        var fields = new List<CompiledSearchField>();
        foreach (var field in source.Fields)
        {
            if (field.Capabilities?.Search is { } search)
            {
                fields.Add(new CompiledSearchField(Bind(source, contextType, field.Id),
                    Match(search.Match), search.Priority));
            }
        }

        return new CompiledSearch(searchText, [.. fields.OrderBy(field => field.Priority)]);
    }

    // The request's sort; without one, a pageable capability's default sort, so pages are stable.
    private CompiledSort[] CompileSort(
        IReadOnlyList<QuerySort>? sorts,
        QueryableDefinition source,
        PagingDefinition? paging,
        Type contextType)
    {
        if (sorts is null || sorts.Count == 0)
        {
            return paging?.DefaultSort.Select((sort, index) => new CompiledSort(
                Bind(source, contextType, sort.Field), Direction(sort.Direction), index)).ToArray() ?? [];
        }

        return sorts
            .OrderBy(sort => sort.Sequence ?? int.MaxValue)
            .Select((sort, index) => new CompiledSort(
                Bind(source, contextType, sort.Field), sort.Direction, index))
            .ToArray();
    }

    private CompiledField Bind(QueryableDefinition source, Type contextType, string id)
    {
        var field = source.GetField(id);
        return new CompiledField(field, definitions.Field(contextType, field.Id));
    }

    private static MatchMode Match(string match) => match switch
    {
        "exact" => MatchMode.Exact,
        "startsWith" => MatchMode.StartsWith,
        "endsWith" => MatchMode.EndsWith,
        "contains" => MatchMode.Contains,
        _ => throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
            $"Search match mode '{match}' has no Queryable execution mapping."),
    };

    private static SortDirection Direction(string direction) => direction switch
    {
        "ascending" => SortDirection.Ascending,
        "descending" => SortDirection.Descending,
        _ => throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
            $"Sort direction '{direction}' has no Queryable execution mapping."),
    };
}

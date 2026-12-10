using System.Text.Json;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Json;
using Kaleido.Queryable.Registry;

namespace Kaleido.Queryable.Http.Server;

/// <summary>
/// Converts a <see cref="QueryApiBody"/> (the HTTP transport shape with string enums
/// and raw JsonElement values) into a <see cref="QueryBody"/> with typed CLR values.
/// This is the HTTP transport's responsibility — core expects filter values to be
/// plain CLR scalars or enums.
/// </summary>
/// <remarks>
/// A refusal names the field and what was expected, never the submitted value: a filter value may be
/// a member's name or identifier, and the message is logged and returned (#520).
/// </remarks>
internal static class QueryBodyResolver
{
    private static readonly QueryableJsonValueResolver Values = new();

    /// <summary>
    /// Converts a transport-level <see cref="QueryApiBody"/> to a runtime
    /// <see cref="QueryBody"/>. Resolves string enum names to their CLR enum values
    /// and coerces <see cref="JsonElement"/> filter values to the field's CLR type.
    /// </summary>
    internal static QueryBody? ToQueryBody(
        this QueryApiBody? apiBody,
        IReadOnlyList<ValueDefinition> fields,
        Type contextType,
        IQueryableV1Definitions definitions)
    {
        if (apiBody is null)
        {
            return null;
        }

        return new QueryBody(
            SearchText: apiBody.SearchText,
            Filter: ResolveFilterNode(apiBody.Filter, fields, contextType, definitions),
            Sort: ResolveSort(apiBody.Sort),
            Page: ResolvePage(apiBody.Page));
    }

    // ── Filter tree ──────────────────────────────────────────────────────────

    // The node's shape is kept as sent - both parts or neither included - so the runtime's
    // validation rejects an invalid node (qry_invalid_filter_node) instead of the transport
    // silently dropping part of the filter.
    private static QueryFilterNode? ResolveFilterNode(
        QueryApiFilterNode? node,
        IReadOnlyList<ValueDefinition> fields,
        Type contextType,
        IQueryableV1Definitions definitions) =>
        node is null
            ? null
            : new QueryFilterNode(
                node.Condition is null ? null : ResolveCondition(node.Condition, fields, contextType, definitions),
                node.Group is null ? null : ResolveGroup(node.Group, fields, contextType, definitions));

    private static QueryFilterCondition ResolveCondition(
        QueryApiFilterCondition condition,
        IReadOnlyList<ValueDefinition> fields,
        Type contextType,
        IQueryableV1Definitions definitions)
    {
        var @operator = ParseFilterOperator(condition.Operator);

        var field = fields.FirstOrDefault(
            f => string.Equals(f.Id, condition.Field, StringComparison.Ordinal));

        var propertyType = field is null ? null : definitions.Field(contextType, field.Id).PropertyType;
        var targetType = propertyType is null ? null : Nullable.GetUnderlyingType(propertyType) ?? propertyType;

        var values =
            condition.Values?
                .Select(v => Values.Resolve(v, targetType, condition.Field))
                .Cast<object?>()
                .ToArray()
            ?? [];

        return new QueryFilterCondition(
            condition.Field,
            @operator,
            values);
    }

    private static QueryFilterGroup ResolveGroup(
        QueryApiFilterGroup group,
        IReadOnlyList<ValueDefinition> fields,
        Type contextType,
        IQueryableV1Definitions definitions) =>
        new(
            ParseLogicalOperator(group.Operator),
            group.Filters?
                .Select(x => ResolveFilterNode(x, fields, contextType, definitions) ?? new QueryFilterNode(Condition: null, Group: null))
                .ToArray()
            ?? []);

    // ── Sort / Page ──────────────────────────────────────────────────────────

    private static QuerySort[]? ResolveSort(
        IReadOnlyList<QueryApiSort>? sort) =>
        sort?
            .Select(x => new QuerySort(
                x.Field,
                ParseSortDirection(x.Direction),
                x.Sequence))
            .ToArray();

    private static QueryPage? ResolvePage(QueryApiPage? page) =>
        page is null
            ? null
            : new QueryPage(page.Size, page.Offset);

    // ── Enum parsing ─────────────────────────────────────────────────────────

    // Each is one of the enum's named values: Enum.TryParse alone also accepts any number ("999"),
    // which the runtime would read as an Or group or fail to sort by (#519).
    private static FilterOperator ParseFilterOperator(string raw) =>
        Values.ParseDefined<FilterOperator>(raw)
        ?? throw new KaleidoValidationException(
            QueryableErrorCodes.UnsupportedOperator,
            $"The filter operator is not valid. Expected one of: {Names<FilterOperator>()}.");

    private static LogicalOperator ParseLogicalOperator(string raw) =>
        Values.ParseDefined<LogicalOperator>(raw)
        ?? throw new KaleidoValidationException(
            QueryableErrorCodes.InvalidLogicalOperator,
            "The logical operator of a filter group is not valid. Expected 'and' or 'or'.");

    private static SortDirection ParseSortDirection(string raw) =>
        Values.ParseDefined<SortDirection>(raw)
        ?? throw new KaleidoValidationException(
            QueryableErrorCodes.InvalidSortDirection,
            "The sort direction is not valid. Expected 'ascending' or 'descending'.");

    // The values a caller may send, as the wire writes them (camelCase).
    private static string Names<TEnum>()
        where TEnum : struct, Enum =>
        string.Join(", ", Enum.GetNames<TEnum>().Select(JsonNamingPolicy.CamelCase.ConvertName));
}

using System.Globalization;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Metadata;
using Kaleido.Queryable.Registry;
using Kaleido.Registry;

namespace Kaleido.Queryable.Query;

/// <summary>
/// <para>
/// Validates incoming QueryRequest instances against
/// the effective Registry V1 source and view definitions.
/// </para>
/// <para>Validation occurs before query compilation and execution.</para>
/// <para>
/// Responsibilities:
///   - Field existence validation
///   - Operator support validation
///   - Search mode validation
///   - Sort validation
///   - Query parameter validation against V1 presence and value schemas
///   - Paging validation
/// </para>
/// <para>
/// This component must not execute queries or perform
/// provider-specific logic.
/// </para>
/// </summary>
internal interface IQueryRequestValidator
{
    /// <summary>
    /// Validates a request against the source's query-context fields and the paging and parameters
    /// independently declared by the selected source or view.
    /// </summary>
    void Validate(IQueryRequest request, QueryableDefinition source, QueryableViewDefinition? view);
}

internal sealed class QueryRequestValidator(
    IRegistryV1ValueEvaluator evaluator,
    IQueryableV1Definitions definitions) : IQueryRequestValidator
{
    public void Validate(IQueryRequest request, QueryableDefinition source, QueryableViewDefinition? view)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(source);

        ValidateParameters(request, view is null ? source.Parameters : view.Parameters);
        ValidateFilter(request.Query?.Filter, source);
        ValidateSearch(request.Query?.SearchText, source);
        ValidateSort(request.Query?.Sort, source);
        ValidatePage(request.Query?.Page, view is null ? source.Paging : view.Paging);
    }

    // The parameters record follows V1 presence and schema rules; an absent record is evaluated
    // as unsupplied against the selected source or view's definitions.
    private void ValidateParameters(IQueryRequest request, IReadOnlyList<ValueDefinition> parameters)
    {
        var values = request.ViewParameters;
        if (values is not null && !request.ViewParametersType.IsInstanceOfType(values))
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidParameterValue,
                "The query parameters do not match their declared CLR type.");
        }

        foreach (var definition in parameters)
        {
            var value = values is null ? null : definitions.Parameter(request.ViewParametersType, definition.Id).GetValue(values);
            var violations = evaluator.Validate(definition, value, supplied: values is not null, definitions);
            if (violations.Count > 0)
            {
                var violation = violations[0];
                throw new KaleidoValidationException(
                    violation.Kind is RegistryV1ViolationKind.Required
                        ? QueryableErrorCodes.MissingParameter
                        : QueryableErrorCodes.InvalidParameterValue,
                    $"Parameter '{violation.Path}' is not valid ({violation.Kind}).");
            }
        }
    }

    private static void ValidateFilterValueTypes(QueryFilterCondition condition)
    {
        foreach (var value in condition.Values)
        {
            if (value is not null)
            {
                ValidateSupportedRuntimeType(condition.Field, value);
            }
        }
    }

    private static void ValidateSupportedRuntimeType(string name, object value)
    {
        var actualType = Nullable.GetUnderlyingType(value.GetType()) ?? value.GetType();
        if (TypeDescriber.IsSupportedType(actualType))
        {
            return;
        }

        throw new KaleidoValidationException(QueryableErrorCodes.UnsupportedRuntimeType,
            $"A value for field '{name}' has unsupported runtime type '{actualType.FullName}'. " +
            "Transport layers must normalize values before invoking Queryable.");
    }

    private const int MaxFilterDepth = 10;

    private static void ValidateFilter(QueryFilterNode? node, QueryableDefinition source, int depth = 0)
    {
        if (node is null)
        {
            return;
        }

        if (depth > MaxFilterDepth)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.FilterDepthExceeded,
                $"Filter expression exceeds the maximum nesting depth of {MaxFilterDepth}.");
        }

        if (node.Condition is not null && node.Group is not null)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterNode,
                "Filter node cannot specify both Condition and Group.");
        }

        if (node.Condition is { } condition)
        {
            ValidateFilterCondition(condition, source);
            return;
        }

        if (node.Group is { } group)
        {
            ValidateFilterGroup(group, source, depth);
            return;
        }

        throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterNode,
            "Filter node must specify either Condition or Group.");
    }

    private static void ValidateFilterGroup(QueryFilterGroup group, QueryableDefinition source, int depth)
    {
        // A cast or a transport that skips the names can carry any number (#519); the runtime would
        // read it as Or.
        if (!Enum.IsDefined(group.Operator))
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidLogicalOperator,
                "The logical operator of a filter group is not valid. Expected 'and' or 'or'.");
        }

        if (group.Filters.Count == 0)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.EmptyFilterGroup,
                "Filter group must contain at least one expression.");
        }

        foreach (var child in group.Filters)
        {
            ValidateFilter(child, source, depth + 1);
        }
    }

    private static void ValidateFilterCondition(QueryFilterCondition condition, QueryableDefinition source)
    {
        if (string.IsNullOrWhiteSpace(condition.Field))
        {
            throw new KaleidoValidationException(QueryableErrorCodes.MissingFilterField, "Filter field is required.");
        }

        var field = source.GetField(condition.Field);
        if (field.Capabilities?.Filter is not { } filter)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.FieldNotFilterable,
                $"Field '{condition.Field}' is not filterable.");
        }

        if (!Enum.IsDefined(condition.Operator) ||
            !filter.Operators.Contains(QueryableV1RegistryContributor.OperatorToken(condition.Operator), StringComparer.Ordinal))
        {
            throw new KaleidoValidationException(QueryableErrorCodes.UnsupportedOperator,
                $"Field '{condition.Field}' does not support operator '{condition.Operator}'.");
        }

        ValidateFilterValueTypes(condition);
    }

    private static void ValidateSearch(string? searchText, QueryableDefinition source)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return;
        }

        if (!source.Fields.Any(field => field.Capabilities?.Search is not null))
        {
            throw new KaleidoValidationException(QueryableErrorCodes.FieldNotSearchable,
                "No searchable fields are defined.");
        }
    }

    private static void ValidateSort(IReadOnlyList<QuerySort>? sorts, QueryableDefinition source)
    {
        if (sorts is null)
        {
            return;
        }

        var duplicates = sorts.GroupBy(sort => sort.Field, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToArray();
        if (duplicates.Length > 0)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.DuplicateSortField,
                $"Duplicate sort fields are not allowed: {string.Join(", ", duplicates)}.");
        }

        foreach (var sort in sorts)
        {
            // As for a group's operator (#519): an undefined direction would fail the sort with a 500.
            if (!Enum.IsDefined(sort.Direction))
            {
                throw new KaleidoValidationException(QueryableErrorCodes.InvalidSortDirection,
                    "The sort direction is not valid. Expected 'ascending' or 'descending'.");
            }

            var field = source.GetField(sort.Field);
            var token = sort.Direction is SortDirection.Ascending ? "ascending" : "descending";
            if (field.Capabilities?.Sort?.Directions.Contains(token, StringComparer.Ordinal) != true)
            {
                throw new KaleidoValidationException(QueryableErrorCodes.FieldNotSortable,
                    $"Field '{sort.Field}' is not sortable in direction '{token}'.");
            }
        }
    }

    private static void ValidatePage(QueryPage? page, PagingDefinition? paging)
    {
        if (page is null)
        {
            return;
        }

        if (paging is null)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.PagingNotSupported,
                "Paging is not supported for this query.");
        }

        if (page.Size is <= 0)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidPageSize,
                string.Create(CultureInfo.InvariantCulture, $"Page size '{page.Size.Value}' must be greater than zero."));
        }

        if (page.Size > paging.MaximumPageSize)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidPageSize,
                string.Create(CultureInfo.InvariantCulture, $"Page size '{page.Size.Value}' exceeds maximum page size '{paging.MaximumPageSize}'."));
        }

        if (page.Offset is < 0)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidPageOffset,
                string.Create(CultureInfo.InvariantCulture, $"Page offset '{page.Offset.Value}' must not be negative."));
        }
    }

}

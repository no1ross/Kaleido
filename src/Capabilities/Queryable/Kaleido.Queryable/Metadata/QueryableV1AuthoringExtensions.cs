using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Metadata;

internal static class QueryableV1AuthoringExtensions
{
    /// <summary>
    /// Builds a view's V1 paging definition from its <see cref="PageableAttribute"/>,
    /// validating the required <c>DefaultSortField</c> against the context type.
    /// </summary>
    internal static PagingDefinition? ToViewPaging(this Type queryViewType, Type contextType, QueryViewAttribute attribute)
    {
        var pageable = queryViewType.GetCustomAttribute<PageableAttribute>();
        return pageable is null ? null : Paging(pageable.ValidateLimits("Query view", queryViewType),
            ValidateDefaultSort("Query view", queryViewType, contextType, attribute.DefaultSortField));
    }

    /// <summary>
    /// Builds a source's V1 paging definition from its <see cref="PageableAttribute"/>. A local
    /// source must declare a sortable <c>DefaultSortField</c>, so its pages are stable; a delegated
    /// source pages in its downstream, which owns the order.
    /// </summary>
    internal static PagingDefinition? ToSourcePaging(
        this Type sourceType, Type contextType, QuerySourceAttribute attribute, QuerySourceKind kind)
    {
        var pageable = sourceType.GetCustomAttribute<PageableAttribute>();
        return pageable is null ? null : Paging(pageable.ValidateLimits("Query source", sourceType),
            kind == QuerySourceKind.Local
                ? ValidateDefaultSort("Query source", sourceType, contextType, attribute.DefaultSortField)
                : null);
    }

    private static PagingDefinition Paging(PageableAttribute pageable, string? defaultSortField) => new()
    {
        DefaultPageSize = pageable.DefaultSize,
        MaximumPageSize = pageable.MaxSize,
        DefaultSort = defaultSortField is null ? [] :
            [new SortDefinition { Field = global::Kaleido.Registry.RegistryV1ValueProjector.Name(defaultSortField), Direction = "ascending" }],
    };

    // Both limits are required and consistent (#519): with a 0 default every page is empty while
    // TotalCount is not, a 0 maximum refuses every explicit size, and a default above the maximum was
    // silently clamped.
    private static PageableAttribute ValidateLimits(this PageableAttribute pageable, string capability, Type capabilityType)
    {
        if (pageable.DefaultSize <= 0 || pageable.MaxSize <= 0 || pageable.DefaultSize > pageable.MaxSize)
        {
            throw new KaleidoConfigurationException(
                QueryableErrorCodes.InvalidRegistration,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{capability} '{capabilityType.Name}' declares [Pageable(DefaultSize = {pageable.DefaultSize}, MaxSize = {pageable.MaxSize})]: both must be greater than zero, and DefaultSize no greater than MaxSize."));
        }

        return pageable;
    }

    // Every declared filter operator must apply to the field's type, the way the query engine
    // (CompiledQueryApplier) builds it; otherwise the registry would advertise an operator that
    // fails every request that uses it. Analyzer KAL2020 reports the same mistakes at compile time.
    internal static IReadOnlyList<FilterOperator> ValidateFilterOperators(
        this PropertyInfo property, IReadOnlyList<FilterOperator> operators)
    {
        var type = property.PropertyType;
        foreach (var @operator in operators)
        {
            var reason = @operator switch
            {
                FilterOperator.Equals or FilterOperator.NotEquals when !Builds(Expression.Equal, type) =>
                    "the type has no equality operator",
                FilterOperator.GreaterThan or FilterOperator.GreaterThanOrEqual or FilterOperator.LessThan or FilterOperator.LessThanOrEqual
                    or FilterOperator.Between or FilterOperator.NotBetween when !Builds(Expression.GreaterThan, type) =>
                    "the type cannot be compared (a number, date, time or other type with comparison operators)",
                FilterOperator.Contains or FilterOperator.NotContains or FilterOperator.StartsWith or FilterOperator.EndsWith
                    when type != typeof(string) =>
                    "it applies to string fields only",
                FilterOperator.IsTrue or FilterOperator.IsFalse when (Nullable.GetUnderlyingType(type) ?? type) != typeof(bool) =>
                    "it applies to bool fields only",
                FilterOperator.IsNull or FilterOperator.IsNotNull when type.IsValueType && Nullable.GetUnderlyingType(type) is null =>
                    "the type cannot be null",
                _ => null,
            };

            if (reason is not null)
            {
                throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                    $"Query context '{property.DeclaringType?.Name}' field '{property.Name}' ({type.Name}) declares filter operator '{@operator}', which does not apply: {reason}.");
            }
        }

        return operators;
    }

    private static bool Builds(Func<Expression, Expression, BinaryExpression> build, Type type)
    {
        try
        {
            build(Expression.Default(type), Expression.Default(type));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // The default sort field, by its declared property name, after checking it exists and is sortable.
    private static string ValidateDefaultSort(
        string capability, Type capabilityType, Type contextType, string? defaultSortField)
    {
        if (string.IsNullOrWhiteSpace(defaultSortField))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                $"{capability} '{capabilityType.Name}' is pageable and must define a DefaultSortField, so its pages are stable.");
        }

        var property = contextType.GetProperty(defaultSortField,
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
            ?? throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                $"{capability} '{capabilityType.Name}' specifies DefaultSortField '{defaultSortField}' which does not exist on query context '{contextType.Name}'.");

        if (!Attribute.IsDefined(property, typeof(SortableAttribute)))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                $"{capability} '{capabilityType.Name}' specifies DefaultSortField '{defaultSortField}' but the field is not marked as sortable.");
        }

        return property.Name;
    }
}

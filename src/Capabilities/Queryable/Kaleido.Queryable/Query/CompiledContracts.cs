using System.Reflection;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Query;

[ExcludeFromCodeCoverage]
internal sealed record CompiledQuery(
    CompiledFilterExpression? Filter,
    CompiledSearch? Search,
    IReadOnlyList<CompiledSort> Sort,
    CompiledPage Page);

[ExcludeFromCodeCoverage]
internal abstract record CompiledFilterExpression;
[ExcludeFromCodeCoverage]
internal sealed record CompiledFilterGroup(LogicalOperator Operator, IReadOnlyList<CompiledFilterExpression> Filters) : CompiledFilterExpression;
[ExcludeFromCodeCoverage]
internal sealed record CompiledFilterCondition(CompiledField Field, FilterOperator Operator, IReadOnlyList<object?> Values) : CompiledFilterExpression;

[ExcludeFromCodeCoverage]
internal sealed record CompiledField(ValueDefinition Definition, PropertyInfo Property);

[ExcludeFromCodeCoverage]
internal sealed record CompiledSearch
(
    string SearchText,
    IReadOnlyList<CompiledSearchField> Fields
);
[ExcludeFromCodeCoverage]
internal sealed record CompiledSearchField
(
    CompiledField Field,
    MatchMode MatchMode,
    int Priority
);

[ExcludeFromCodeCoverage]
internal sealed record CompiledSort(CompiledField Field, SortDirection Direction, int Sequence);
[ExcludeFromCodeCoverage]
internal sealed record CompiledPage(int Size, int Offset);

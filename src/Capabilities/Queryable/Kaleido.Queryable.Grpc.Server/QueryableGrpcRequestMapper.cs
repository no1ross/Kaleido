using System.Text.Json;
using Google.Protobuf;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Queryable.Json;

namespace Kaleido.Queryable.Grpc.Server;

internal interface IQueryableGrpcRequestMapper
{
    QueryBody? Resolve(QueryRequestV1 request, IReadOnlyList<ValueDefinition> fields, Type contextType,
        IQueryableV1Definitions definitions);

    object? Parameters(ByteString payload, Type parameterType);
}

internal sealed class QueryableGrpcRequestMapper : IQueryableGrpcRequestMapper
{
    private const int MaxDynamicValueBytes = 65_536;
    private readonly QueryableJsonValueResolver _values = new();

    public QueryBody? Resolve(QueryRequestV1 request, IReadOnlyList<ValueDefinition> fields, Type contextType,
        IQueryableV1Definitions definitions)
    {
        if (!request.HasSearchText && request.Filter is null && request.Sort.Count == 0 && request.Page is null)
        {
            return null;
        }

        return new QueryBody(
            SearchText: request.HasSearchText ? request.SearchText : null,
            Filter: request.Filter is null ? null : Filter(request.Filter, fields, contextType, definitions),
            Sort: request.Sort.Count == 0 ? null : [.. request.Sort.Select(Sort)],
            Page: request.Page is null ? null : new QueryPage(request.Page.HasSize ? request.Page.Size : null,
                request.Page.HasOffset ? request.Page.Offset : null));
    }

    public object? Parameters(ByteString payload, Type parameterType)
    {
        if (payload.Length == 0)
        {
            return null;
        }

        if (payload.Length > MaxDynamicValueBytes)
        {
            throw InvalidParameters();
        }

        try
        {
            return JsonSerializer.Deserialize(payload.Span, parameterType, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            throw InvalidParameters();
        }
    }

    private QueryFilterNode Filter(QueryFilterV1 filter, IReadOnlyList<ValueDefinition> fields, Type contextType,
        IQueryableV1Definitions definitions) => filter.NodeCase switch
        {
            QueryFilterV1.NodeOneofCase.Condition => new QueryFilterNode(
                Condition(filter.Condition, fields, contextType, definitions), Group: null),
            QueryFilterV1.NodeOneofCase.Group => new QueryFilterNode(Condition: null,
                Group(filter.Group, fields, contextType, definitions)),
            _ => new QueryFilterNode(Condition: null, Group: null),
        };

    private QueryFilterCondition Condition(QueryConditionV1 condition, IReadOnlyList<ValueDefinition> fields,
        Type contextType, IQueryableV1Definitions definitions)
    {
        var field = fields.FirstOrDefault(value => string.Equals(value.Id, condition.Field, StringComparison.Ordinal));
        var propertyType = field is null ? null : definitions.Field(contextType, field.Id).PropertyType;
        var targetType = propertyType is null ? null : Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        return new QueryFilterCondition(condition.Field,
            _values.ParseDefined<FilterOperator>(condition.Operator) ?? throw new KaleidoValidationException(
                QueryableErrorCodes.UnsupportedOperator, "The filter operator is not valid."),
            [.. condition.ValuesJson.Select(value => Scalar(value, targetType, condition.Field))]);
    }

    private object? Scalar(ByteString value, Type? targetType, string field)
    {
        if (value.Length > MaxDynamicValueBytes)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterValue,
                $"A value for field '{field}' is too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(value.Memory);
            return _values.Resolve(document.RootElement, targetType, field);
        }
        catch (JsonException failure)
        {
            throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterValue,
                $"A value for field '{field}' is not valid JSON.", failure);
        }
    }

    private QueryFilterGroup Group(QueryGroupV1 group, IReadOnlyList<ValueDefinition> fields, Type contextType,
        IQueryableV1Definitions definitions) => new(
        _values.ParseDefined<LogicalOperator>(group.Operator) ?? throw new KaleidoValidationException(
            QueryableErrorCodes.InvalidLogicalOperator, "The logical operator must be 'and' or 'or'."),
        [.. group.Filters.Select(filter => Filter(filter, fields, contextType, definitions))]);

    private QuerySort Sort(QuerySortV1 sort) => new(sort.Field,
        _values.ParseDefined<SortDirection>(sort.Direction) ?? throw new KaleidoValidationException(
            QueryableErrorCodes.InvalidSortDirection, "The sort direction must be 'ascending' or 'descending'."),
        sort.HasSequence ? sort.Sequence : null);

    private static KaleidoValidationException InvalidParameters() => new(QueryableErrorCodes.InvalidParameterValue,
        "The Queryable parameters are not valid JSON of the declared type.");
}

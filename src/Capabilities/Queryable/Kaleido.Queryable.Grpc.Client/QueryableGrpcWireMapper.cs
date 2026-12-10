using System.Text.Json;
using Google.Protobuf;
using Kaleido.Queryable.Grpc.V1;

namespace Kaleido.Queryable.Grpc.Client;

internal interface IQueryableGrpcWireMapper
{
    QueryRequestV1 ToWire(string source, string? view, IQueryRequest request);

    QueryResult<TResult> FromWire<TResult>(QueryReplyV1 reply) where TResult : class;
}

internal sealed class QueryableGrpcWireMapper : IQueryableGrpcWireMapper
{
    private const int MaxDynamicValueBytes = 65_536;

    public QueryRequestV1 ToWire(string source, string? view, IQueryRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(request);
        var wire = new QueryRequestV1 { Source = source, View = view ?? string.Empty };
        if (request.Query is { } body)
        {
            if (body.SearchText is { } search)
            {
                wire.SearchText = search;
            }

            if (body.Filter is { } filter)
            {
                wire.Filter = Filter(filter);
            }

            wire.Sort.Add((body.Sort ?? []).Select(sort =>
            {
                var result = new QuerySortV1 { Field = sort.Field, Direction = sort.Direction.ToString() };
                if (sort.Sequence is { } sequence)
                {
                    result.Sequence = sequence;
                }
                return result;
            }));
            if (body.Page is { } page)
            {
                wire.Page = new QueryPageV1();
                if (page.Size is { } size)
                {
                    wire.Page.Size = size;
                }

                if (page.Offset is { } offset)
                {
                    wire.Page.Offset = offset;
                }
            }
        }

        if (request.ViewParameters is { } parameters)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(parameters, request.ViewParametersType, JsonSerializerOptions.Web);
            if (bytes.Length > MaxDynamicValueBytes)
            {
                throw new KaleidoValidationException(QueryableErrorCodes.InvalidParameterValue,
                    "The Queryable parameters exceed the gRPC dynamic-value limit.");
            }

            wire.ParametersJson = ByteString.CopyFrom(bytes);
        }

        return wire;
    }

    public QueryResult<TResult> FromWire<TResult>(QueryReplyV1 reply) where TResult : class
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.TotalCount is < 0 or > int.MaxValue || reply.Offset < 0 || reply.PageSize < 0)
        {
            throw InvalidResponse();
        }

        var rows = new List<TResult>(reply.Rows.Count);
        foreach (var row in reply.Rows)
        {
            if (row.ValueJson.Length > MaxDynamicValueBytes)
            {
                throw InvalidResponse();
            }

            try
            {
                rows.Add(JsonSerializer.Deserialize<TResult>(row.ValueJson.Span, JsonSerializerOptions.Web)
                    ?? throw InvalidResponse());
            }
            catch (JsonException failure)
            {
                throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
                    "The remote gRPC query returned a row that does not match the requested result type.", failure);
            }
        }

        return new QueryResult<TResult>((int)reply.TotalCount, reply.Offset, reply.PageSize, rows);
    }

    private static QueryFilterV1 Filter(QueryFilterNode node)
    {
        var wire = new QueryFilterV1();
        if (node.Condition is { } condition)
        {
            var values = condition.Values.Select(value =>
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
                if (bytes.Length > MaxDynamicValueBytes)
                {
                    throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterValue,
                        $"A value for field '{condition.Field}' exceeds the gRPC dynamic-value limit.");
                }

                return ByteString.CopyFrom(bytes);
            });
            wire.Condition = new QueryConditionV1 { Field = condition.Field, Operator = condition.Operator.ToString() };
            wire.Condition.ValuesJson.Add(values);
        }
        else if (node.Group is { } group)
        {
            wire.Group = new QueryGroupV1 { Operator = group.Operator.ToString() };
            wire.Group.Filters.Add(group.Filters.Select(Filter));
        }

        return wire;
    }

    private static KaleidoFrameworkException InvalidResponse() => new(FrameworkErrorCodes.TypeMismatch,
        "The remote gRPC query returned an invalid result envelope.");
}

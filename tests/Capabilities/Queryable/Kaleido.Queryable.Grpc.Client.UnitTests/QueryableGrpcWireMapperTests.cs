using System.Text.Json;
using Google.Protobuf;
using Kaleido.Exceptions;

namespace Kaleido.Queryable.Grpc.Client.UnitTests;

public sealed class QueryableGrpcWireMapperTests : SutFixture
{
    private static QueryableGrpcWireMapper CreateSut() => new();

    [Fact]
    public void ToWire_PreservesOptionalSortPageAndFilterValues()
    {
        var request = new QueryRequest(new QueryBody(
            Filter: new QueryFilterNode(new QueryFilterCondition("name", FilterOperator.Equals, ["one"]), Group: null),
            Sort: [new QuerySort("name", SortDirection.Ascending)], Page: new QueryPage(Size: null, Offset: 0)));

        var wire = CreateSut().ToWire("catalog", view: null, request);

        Assert.Equal("catalog", wire.Source);
        Assert.Equal("\"one\"", wire.Filter.Condition.ValuesJson[0].ToStringUtf8());
        Assert.False(Assert.Single(wire.Sort).HasSequence);
        Assert.False(wire.Page.HasSize);
        Assert.True(wire.Page.HasOffset);
    }

    [Fact]
    public void ToWire_PreservesSearchNestedGroupPagingAndViewParameters()
    {
        var group = new QueryFilterNode(Condition: null, new QueryFilterGroup(LogicalOperator.And,
            [new QueryFilterNode(new QueryFilterCondition("name", FilterOperator.Equals, ["one"]), Group: null)]));
        var request = new QueryRequest<Parameters>(new Parameters { Category = "all" }, new QueryBody(
            SearchText: "needle", Filter: group, Sort: [new QuerySort("name", SortDirection.Descending, Sequence: 2)],
            Page: new QueryPage(Size: 5, Offset: null)));

        var wire = CreateSut().ToWire("catalog", "top", request);

        Assert.Equal("top", wire.View);
        Assert.Equal("needle", wire.SearchText);
        Assert.True(wire.Page.HasSize);
        Assert.False(wire.Page.HasOffset);
        Assert.Equal(5, wire.Page.Size);
        Assert.Equal(2, Assert.Single(wire.Sort).Sequence);
        Assert.Equal(LogicalOperator.And.ToString(), wire.Filter.Group.Operator);
        Assert.Equal("\"one\"", Assert.Single(Assert.Single(wire.Filter.Group.Filters).Condition.ValuesJson).ToStringUtf8());
        using var parameters = JsonDocument.Parse(wire.ParametersJson.Memory);
        Assert.Equal("all", parameters.RootElement.GetProperty("category").GetString());
    }

    [Fact]
    public void ToWire_RejectsOversizedParameterAndFilterPayloads()
    {
        var mapper = CreateSut();
        var large = new string('x', 65_537);
        var parameters = new QueryRequest<Parameters>(new Parameters { Category = large }, Query: null);
        var filter = new QueryRequest(new QueryBody(Filter: new QueryFilterNode(
            new QueryFilterCondition("name", FilterOperator.Equals, [large]), Group: null)));

        var oversizedParameters = Assert.Throws<KaleidoValidationException>(() => mapper.ToWire("catalog", "top", parameters));
        var oversizedFilter = Assert.Throws<KaleidoValidationException>(() => mapper.ToWire("catalog", view: null, filter));

        Assert.Equal(QueryableErrorCodes.InvalidParameterValue, oversizedParameters.Code);
        Assert.Equal(QueryableErrorCodes.InvalidFilterValue, oversizedFilter.Code);
    }

    [Fact]
    public void FromWire_DeserializesRowsAndRejectsInvalidEnvelopes()
    {
        var reply = new QueryReplyV1 { TotalCount = 1, Offset = 0, PageSize = 50 };
        reply.Rows.Add(new QueryRowV1 { ValueJson = ByteString.CopyFromUtf8("{\"name\":\"one\"}") });

        var result = CreateSut().FromWire<Row>(reply);

        Assert.Equal("one", Assert.Single(result.Results).Name);
        Assert.Throws<KaleidoFrameworkException>(() => CreateSut().FromWire<Row>(new QueryReplyV1 { TotalCount = -1 }));
        var oversized = new QueryReplyV1();
        oversized.Rows.Add(new QueryRowV1 { ValueJson = ByteString.CopyFrom(new byte[65_537]) });
        Assert.Throws<KaleidoFrameworkException>(() => CreateSut().FromWire<Row>(oversized));
    }

    [Fact]
    public void FromWire_RejectsNullOrMalformedRowsWithoutReturningPartialResults()
    {
        var mapper = CreateSut();
        var absent = new QueryReplyV1 { TotalCount = 1 };
        absent.Rows.Add(new QueryRowV1 { ValueJson = ByteString.CopyFromUtf8("null") });
        var malformed = new QueryReplyV1 { TotalCount = 1 };
        malformed.Rows.Add(new QueryRowV1 { ValueJson = ByteString.CopyFromUtf8("{private") });

        var empty = Assert.Throws<KaleidoFrameworkException>(() => mapper.FromWire<Row>(absent));
        var invalid = Assert.Throws<KaleidoFrameworkException>(() => mapper.FromWire<Row>(malformed));

        Assert.Equal(FrameworkErrorCodes.TypeMismatch, empty.Code);
        Assert.Equal(FrameworkErrorCodes.TypeMismatch, invalid.Code);
        Assert.DoesNotContain("private", invalid.Message, StringComparison.Ordinal);
    }

    private sealed record Parameters
    {
        public string Category { get; init; } = string.Empty;
    }

    private sealed record Row(string Name);
}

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

    private sealed record Row(string Name);
}

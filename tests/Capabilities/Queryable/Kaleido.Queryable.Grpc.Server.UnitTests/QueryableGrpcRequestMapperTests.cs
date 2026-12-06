using Google.Protobuf;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Queryable.Grpc.Server.UnitTests;

public sealed class QueryableGrpcRequestMapperTests : SutFixture
{
    private static QueryableGrpcRequestMapper CreateSut() => new();

    [Fact]
    public void Resolve_PreservesOptionalPageSortAndNestedFilterValues()
    {
        var definitions = new Mock<IQueryableV1Definitions>();
        definitions.Setup(x => x.Field(typeof(Record), "count")).Returns(typeof(Record).GetProperty(nameof(Record.Count))
            ?? throw new InvalidOperationException("The test record has no count property."));
        var request = new QueryRequestV1
        {
            Source = "catalog",
            Filter = new QueryFilterV1
            {
                Condition = new QueryConditionV1
                {
                    Field = "count",
                    Operator = "greaterThan",
                    ValuesJson = { ByteString.CopyFromUtf8("1") },
                },
            },
            Page = new QueryPageV1 { Size = 1 },
        };
        request.Sort.Add(new QuerySortV1 { Field = "count", Direction = "descending", Sequence = 0 });

        var body = Assert.IsType<QueryBody>(CreateSut().Resolve(request,
            [new ValueDefinition { Id = "count", Presence = new PresenceDefinition { Required = false, Nullable = false }, Schema = new ValueSchema { Type = "integer" } }], typeof(Record), definitions.Object));

        Assert.Equal(1, Assert.IsType<int>(Assert.Single(Assert.IsType<QueryFilterCondition>(body.Filter?.Condition).Values)));
        Assert.Equal(1, body.Page?.Size);
        Assert.Null(body.Page?.Offset);
        Assert.Equal(0, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<QuerySort>>(body.Sort)).Sequence);
    }

    [Fact]
    public void Resolve_RejectsMalformedDynamicJsonWithoutIncludingItsValue()
    {
        var request = new QueryRequestV1
        {
            Filter = new QueryFilterV1
            {
                Condition = new QueryConditionV1
                {
                    Field = "unknown",
                    Operator = "equals",
                    ValuesJson = { ByteString.CopyFromUtf8("{private") },
                },
            },
        };

        var failure = Assert.Throws<KaleidoValidationException>(() => CreateSut().Resolve(request, [],
            typeof(Record), Mock.Of<IQueryableV1Definitions>()));

        Assert.Equal(QueryableErrorCodes.InvalidFilterValue, failure.Code);
        Assert.DoesNotContain("private", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parameters_RejectsMalformedPayloadAndKeepsAbsentParametersNull()
    {
        Assert.Null(CreateSut().Parameters(ByteString.Empty, typeof(Record)));
        Assert.Throws<KaleidoValidationException>(() => CreateSut().Parameters(ByteString.CopyFromUtf8("{"), typeof(Record)));
    }

    private sealed record Record
    {
        public int Count { get; init; }
    }
}

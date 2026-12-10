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
    public void Resolve_AbsentBodyIsNullButPresentSearchTextIsPreserved()
    {
        var mapper = CreateSut();
        var definitions = Mock.Of<IQueryableV1Definitions>();

        Assert.Null(mapper.Resolve(new QueryRequestV1(), [], typeof(Record), definitions));
        var searched = mapper.Resolve(new QueryRequestV1 { SearchText = "needle" }, [], typeof(Record), definitions);

        Assert.Equal("needle", Assert.IsType<QueryBody>(searched).SearchText);
        Assert.Null(searched.Filter);
        Assert.Null(searched.Page);
    }

    [Fact]
    public void Resolve_EmptyFilterDoesNotInventAnOperationOrTypedValue()
    {
        var request = new QueryRequestV1 { Filter = new QueryFilterV1() };

        var body = Assert.IsType<QueryBody>(CreateSut().Resolve(request, [], typeof(Record), Mock.Of<IQueryableV1Definitions>()));

        Assert.Null(body.Filter?.Condition);
        Assert.Null(body.Filter?.Group);
    }

    [Fact]
    public void Resolve_MapsNestedGroupsOptionalPagingAndTypedParameters()
    {
        var definitions = new Mock<IQueryableV1Definitions>();
        definitions.Setup(x => x.Field(typeof(Record), "count")).Returns(typeof(Record).GetProperty(nameof(Record.Count))
            ?? throw new InvalidOperationException("The test record has no count property."));
        var request = new QueryRequestV1
        {
            Filter = new QueryFilterV1
            {
                Group = new QueryGroupV1
                {
                    Operator = "and",
                    Filters = { new QueryFilterV1
                    {
                        Condition = new QueryConditionV1
                        {
                            Field = "count", Operator = "equals", ValuesJson = { ByteString.CopyFromUtf8("2") },
                        },
                    } },
                },
            },
            Page = new QueryPageV1 { Offset = 2 },
        };
        request.Sort.Add(new QuerySortV1 { Field = "count", Direction = "ascending" });
        var mapper = CreateSut();

        var body = Assert.IsType<QueryBody>(mapper.Resolve(request,
            [new ValueDefinition { Id = "count", Presence = new PresenceDefinition { Required = false, Nullable = false }, Schema = new ValueSchema { Type = "integer" } }],
            typeof(Record), definitions.Object));
        var group = Assert.IsType<QueryFilterGroup>(body.Filter?.Group);
        Assert.Equal(LogicalOperator.And, group.Operator);
        Assert.Equal(2, Assert.IsType<int>(Assert.Single(Assert.IsType<QueryFilterCondition>(Assert.Single(group.Filters).Condition).Values)));
        Assert.Equal(2, body.Page?.Offset);
        Assert.Null(body.Page?.Size);
        Assert.Null(Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<QuerySort>>(body.Sort)).Sequence);
        Assert.Equal(2, Assert.IsType<Record>(mapper.Parameters(ByteString.CopyFromUtf8("{\"count\":2}"), typeof(Record))).Count);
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
    public void Resolve_RejectsOversizedScalarAndUndefinedFilterOrSortOperators()
    {
        var mapper = CreateSut();
        var definitions = Mock.Of<IQueryableV1Definitions>();
        var filter = new QueryFilterV1
        {
            Condition = new QueryConditionV1
            {
                Field = "count",
                Operator = "equals",
                ValuesJson = { ByteString.CopyFrom(new byte[65_537]) },
            },
        };
        var tooLarge = Assert.Throws<KaleidoValidationException>(() => mapper.Resolve(
            new QueryRequestV1 { Filter = filter }, [], typeof(Record), definitions));
        filter.Condition.Operator = "not-an-operator";
        var badOperator = Assert.Throws<KaleidoValidationException>(() => mapper.Resolve(
            new QueryRequestV1 { Filter = filter }, [], typeof(Record), definitions));
        var badGroup = Assert.Throws<KaleidoValidationException>(() => mapper.Resolve(
            new QueryRequestV1 { Filter = new QueryFilterV1 { Group = new QueryGroupV1 { Operator = "not-logical" } } },
            [], typeof(Record), definitions));
        var badSortRequest = new QueryRequestV1();
        badSortRequest.Sort.Add(new QuerySortV1 { Field = "count", Direction = "sideways" });
        var badSort = Assert.Throws<KaleidoValidationException>(() => mapper.Resolve(badSortRequest, [], typeof(Record), definitions));

        Assert.Equal(QueryableErrorCodes.InvalidFilterValue, tooLarge.Code);
        Assert.Equal(QueryableErrorCodes.UnsupportedOperator, badOperator.Code);
        Assert.Equal(QueryableErrorCodes.InvalidLogicalOperator, badGroup.Code);
        Assert.Equal(QueryableErrorCodes.InvalidSortDirection, badSort.Code);
    }

    [Fact]
    public void Parameters_RejectsMalformedPayloadAndKeepsAbsentParametersNull()
    {
        Assert.Null(CreateSut().Parameters(ByteString.Empty, typeof(Record)));
        Assert.Throws<KaleidoValidationException>(() => CreateSut().Parameters(ByteString.CopyFromUtf8("{"), typeof(Record)));
        var oversized = Assert.Throws<KaleidoValidationException>(() => CreateSut().Parameters(
            ByteString.CopyFrom(new byte[65_537]), typeof(Record)));
        Assert.Equal(QueryableErrorCodes.InvalidParameterValue, oversized.Code);
    }

    private sealed record Record
    {
        public int Count { get; init; }
    }
}

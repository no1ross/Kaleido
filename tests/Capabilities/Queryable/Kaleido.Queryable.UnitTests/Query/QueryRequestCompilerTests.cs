using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Queryable.Registry;

namespace Kaleido.Queryable.Query.UnitTests;

public sealed class QueryRequestCompilerTests : Kaleido.UnitTests.SutFixture
{
    private QueryRequestCompiler Sut => CreateSut();

    private static QueryRequestCompiler CreateSut()
    {
        var bindings = new Mock<IQueryableV1Definitions>();
        bindings.Setup(x => x.Field(typeof(TestRecord), It.IsAny<string>()))
            .Returns((Type _, string id) => typeof(TestRecord).GetProperties()
                .Single(property => string.Equals(global::Kaleido.Registry.RegistryV1ValueProjector.Name(property.Name), id, StringComparison.Ordinal)));
        return new QueryRequestCompiler(bindings.Object);
    }

    [Fact]
    public void Compile_UsesSourceAndIndependentViewPagingDefaults()
    {
        Assert.Equal(25, Compile(new QueryRequest(), Source()).Page.Size);
        Assert.Equal(10, Compile(new QueryRequest(), Source(), View()).Page.Size);
        Assert.Equal(50, Compile(new QueryRequest(), Source() with { Paging = null }).Page.Size);
        Assert.Equal(50, Compile(new QueryRequest(), Source(), View() with { Paging = null }).Page.Size);
    }

    [Fact]
    public void Compile_PageWithoutSize_UsesSelectedDefaultAndRequestOffset()
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(null, 20)));

        Assert.Equal((25, 20), (Compile(request, Source()).Page.Size, Compile(request, Source()).Page.Offset));
        Assert.Equal((10, 20), (Compile(request, Source(), View()).Page.Size, Compile(request, Source(), View()).Page.Offset));
    }

    [Fact]
    public void Compile_ClampsRequestedPageSizeToSelectedMaximum()
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(500, 3)));

        Assert.Equal((100, 3), (Compile(request, Source()).Page.Size, Compile(request, Source()).Page.Offset));
        Assert.Equal((20, 3), (Compile(request, Source(), View()).Page.Size, Compile(request, Source(), View()).Page.Offset));
    }

    [Fact]
    public void Compile_ConditionUsesCanonicalV1DefinitionAndBoundClrProperty()
    {
        var request = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A")));

        var condition = Assert.IsType<CompiledFilterCondition>(Compile(request, Source()).Filter);

        Assert.Equal("code", condition.Field.Definition.Id);
        Assert.Equal(nameof(TestRecord.Code), condition.Field.Property.Name);
        Assert.Equal(FilterOperator.Equals, condition.Operator);
        Assert.Equal("A", Assert.Single(condition.Values));
    }

    [Fact]
    public void Compile_NestedFilterGroupPreservesItsOperatorAndChildren()
    {
        var request = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateGroup(
            LogicalOperator.And,
            QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A"),
            QueryFilterNode.CreateGroup(LogicalOperator.Or,
                QueryFilterNode.CreateCondition("name", FilterOperator.Contains, "A")))));

        var group = Assert.IsType<CompiledFilterGroup>(Compile(request, Source()).Filter);

        Assert.Equal(LogicalOperator.And, group.Operator);
        Assert.Equal(2, group.Filters.Count);
    }

    [Fact]
    public void Compile_SearchFieldsFollowV1PriorityAndMatchMode()
    {
        var search = Assert.IsType<CompiledSearch>(Compile(new QueryRequest(new QueryBody(SearchText: "abc")), Source()).Search);

        Assert.Equal("abc", search.SearchText);
        Assert.Equal(["name", "region"], search.Fields.Select(x => x.Field.Definition.Id));
        Assert.Equal([MatchMode.Contains, MatchMode.Contains], search.Fields.Select(x => x.MatchMode));
    }

    [Fact]
    public void Compile_RequestedSortsFollowSequenceBeforeUnsequencedSorts()
    {
        var request = new QueryRequest(new QueryBody(Sort:
        [
            new QuerySort("region", SortDirection.Descending),
            new QuerySort("code", SortDirection.Ascending, 1),
        ]));

        var result = Compile(request, Source());

        Assert.Equal(["code", "region"], result.Sort.Select(x => x.Field.Definition.Id));
        Assert.Equal([0, 1], result.Sort.Select(x => x.Sequence));
    }

    [Fact]
    public void Compile_UsesEveryDeclaredDefaultSortAndDirection()
    {
        var paging = Paging(10, 20) with
        {
            DefaultSort =
            [
                new SortDefinition { Field = "region", Direction = "descending" },
                new SortDefinition { Field = "code", Direction = "ascending" },
            ],
        };

        var result = Compile(new QueryRequest(), Source() with { Paging = paging });

        Assert.Equal(["region", "code"], result.Sort.Select(x => x.Field.Definition.Id));
        Assert.Equal([SortDirection.Descending, SortDirection.Ascending], result.Sort.Select(x => x.Direction));
    }

    [Fact]
    public void Compile_RequestedSortOverridesDefaultSort()
    {
        var paging = Paging(10, 20) with
        {
            DefaultSort = [new SortDefinition { Field = "region", Direction = "ascending" }],
        };
        var source = Source() with { Paging = paging };
        var request = new QueryRequest(new QueryBody(Sort: [new QuerySort("code", SortDirection.Descending)]));

        var sort = Assert.Single(Compile(request, source).Sort);

        Assert.Equal("code", sort.Field.Definition.Id);
        Assert.Equal(SortDirection.Descending, sort.Direction);
    }

    [Fact]
    public void Compile_NoSortOrDefault_LeavesQueryUnsorted()
    {
        Assert.Empty(Compile(new QueryRequest(), Source()).Sort);
        Assert.Empty(Compile(new QueryRequest(), Source() with { Paging = null }).Sort);
    }

    [Fact]
    public void Compile_MissingOrWrongCaseField_ThrowsV1FieldError()
    {
        foreach (var id in new[] { "Missing", "Code" })
        {
            var request = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition(id, FilterOperator.Equals, "A")));

            var exception = Assert.Throws<KaleidoValidationException>(() => Compile(request, Source()));

            Assert.Equal(QueryableErrorCodes.InvalidField, exception.Code);
            Assert.Contains($"Field '{id}' does not exist", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Compile_WhenRequestOrDefinitionIsNull_Throws()
    {
        Assert.Equal("request", Assert.Throws<ArgumentNullException>(() => Sut.Compile(null!, Source(), null, typeof(TestRecord))).ParamName);
        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => Sut.Compile(new QueryRequest(), null!, null, typeof(TestRecord))).ParamName);
    }

    [Fact]
    public void Compile_InvalidFilterNode_Throws()
    {
        var condition = new QueryFilterCondition("code", FilterOperator.Equals, ["A"]);
        var group = new QueryFilterGroup(LogicalOperator.And, []);

        Assert.Equal(QueryableErrorCodes.InvalidFilterNode, Assert.Throws<KaleidoValidationException>(
            () => Compile(new QueryRequest(new QueryBody(Filter: new QueryFilterNode(condition, group))), Source())).Code);
        Assert.Equal(QueryableErrorCodes.InvalidFilterNode, Assert.Throws<KaleidoValidationException>(
            () => Compile(new QueryRequest(new QueryBody(Filter: new QueryFilterNode(null, null))), Source())).Code);
    }

    [Theory]
    [InlineData("exact", MatchMode.Exact)]
    [InlineData("startsWith", MatchMode.StartsWith)]
    [InlineData("endsWith", MatchMode.EndsWith)]
    [InlineData("contains", MatchMode.Contains)]
    public void Compile_UsesEachDeclaredV1SearchMatchToken(string token, MatchMode expected)
    {
        var field = Field("code", search: new SearchCapability { Priority = 1, Match = token });
        var source = Source() with { Fields = [field] };

        var search = Assert.IsType<CompiledSearch>(Compile(new QueryRequest(new QueryBody(SearchText: "abc")), source).Search);

        var selected = Assert.Single(search.Fields);
        Assert.Same(field, selected.Field.Definition);
        Assert.Equal(nameof(TestRecord.Code), selected.Field.Property.Name);
        Assert.Equal(expected, selected.MatchMode);
    }

    [Fact]
    public void Compile_OrdersSearchByDeclaredV1Priorities()
    {
        var source = Source() with
        {
            Fields =
            [
                Field("code", search: new SearchCapability { Priority = int.MaxValue, Match = "exact" }),
                Field("name", search: new SearchCapability { Priority = 3, Match = "contains" }),
            ],
        };

        var search = Assert.IsType<CompiledSearch>(Compile(new QueryRequest(new QueryBody(SearchText: "abc")), source).Search);

        Assert.Equal(["name", "code"], search.Fields.Select(field => field.Field.Definition.Id));
        Assert.Equal([3, int.MaxValue], search.Fields.Select(field => field.Priority));
    }

    [Fact]
    public void Compile_ViewDefaultSortNeverInheritsSourceDefaultSort()
    {
        var sourcePaging = Paging(25, 100) with
        {
            DefaultSort = [new SortDefinition { Field = "code", Direction = "ascending" }],
        };
        var viewPaging = Paging(10, 20) with
        {
            DefaultSort = [new SortDefinition { Field = "region", Direction = "descending" }],
        };
        var source = Source() with { Paging = sourcePaging };
        var view = View() with { Paging = viewPaging };

        Assert.Equal("code", Assert.Single(Compile(new QueryRequest(), source).Sort).Field.Definition.Id);
        Assert.Equal("region", Assert.Single(Compile(new QueryRequest(), source, view).Sort).Field.Definition.Id);
        Assert.Empty(Compile(new QueryRequest(), source, view with { Paging = null }).Sort);
    }

    [Fact]
    public void Compile_EmptyFilterAndBlankSearchDoNotCompileExpressions()
    {
        var result = Compile(new QueryRequest(new QueryBody(SearchText: " ")), Source());

        Assert.Null(result.Filter);
        Assert.Null(result.Search);
    }

    [Fact]
    public void Compile_UnknownMatchToken_RejectsTheInvalidV1Definition()
    {
        var source = Source() with { Fields = [Field("name", search: new SearchCapability { Priority = 1, Match = "unknown" })] };

        var exception = Assert.Throws<KaleidoFrameworkException>(
            () => Compile(new QueryRequest(new QueryBody(SearchText: "abc")), source));

        Assert.Equal(FrameworkErrorCodes.TypeMismatch, exception.Code);
    }

    [Fact]
    public void Compile_UnknownSortToken_RejectsTheInvalidV1Definition()
    {
        var paging = Paging(10, 20) with
        {
            DefaultSort = [new SortDefinition { Field = "code", Direction = "sideways" }],
        };
        var source = Source() with { Paging = paging };

        Assert.Equal(FrameworkErrorCodes.TypeMismatch, Assert.Throws<KaleidoFrameworkException>(
            () => Compile(new QueryRequest(), source)).Code);
    }

    private CompiledQuery Compile(IQueryRequest request, QueryableDefinition source, QueryableViewDefinition? view = null) =>
        Sut.Compile(request, source, view, typeof(TestRecord));

    private static QueryableDefinition Source() => new()
    {
        Id = "TestSource",
        Paging = Paging(25, 100),
        Fields =
        [
            Field("code", filter: ["equals"], sort: true),
            Field("name", search: new SearchCapability { Priority = 1, Match = "contains" }),
            Field("region", search: new SearchCapability { Priority = 2, Match = "contains" }, sort: true),
        ],
    };

    private static QueryableViewDefinition View() => new()
    {
        Id = "test-view",
        Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
        Paging = Paging(10, 20),
    };

    private static PagingDefinition Paging(int size, int maximum) => new()
    {
        DefaultPageSize = size,
        MaximumPageSize = maximum,
    };

    private static ValueDefinition Field(
        string id,
        IReadOnlyList<string>? filter = null,
        SearchCapability? search = null,
        bool sort = false) =>
        new()
        {
            Id = id,
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
            Capabilities = new FieldCapabilities
            {
                Filter = filter is null ? null : new FilterCapability { Operators = filter },
                Search = search,
                Sort = sort ? new SortCapability { Directions = ["ascending", "descending"] } : null,
            },
        };

    private sealed class TestRecord
    {
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Region { get; init; } = string.Empty;
    }
}

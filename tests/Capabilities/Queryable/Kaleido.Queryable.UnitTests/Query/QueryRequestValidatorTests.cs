using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Queryable.Registry;
using Kaleido.Registry;

namespace Kaleido.Queryable.Query.UnitTests;

public sealed class QueryRequestValidatorTests : Kaleido.UnitTests.SutFixture
{
    private QueryRequestValidator Sut => CreateSut();

    private static QueryRequestValidator CreateSut(IRegistryV1ValueEvaluator? evaluator = null)
    {
        var definitions = new Mock<IQueryableV1Definitions>();
        definitions.Setup(x => x.Parameter(It.IsAny<Type>(), It.IsAny<string>()))
            .Returns((Type type, string id) => type.GetProperties().Single(property =>
                string.Equals(RegistryV1ValueProjector.Name(property.Name), id, StringComparison.Ordinal)));
        var rules = new Mock<IRegistryV1ValueEvaluator>();
        rules.Setup(x => x.Validate(It.IsAny<ValueDefinition>(), It.IsAny<object?>(), It.IsAny<bool>(), It.IsAny<IRegistryV1ValueReader?>()))
            .Returns([]);
        return new QueryRequestValidator(evaluator ?? rules.Object, definitions.Object);
    }

    [Fact]
    public void Validate_ValidSourceQuery_DoesNotThrow()
    {
        var request = new QueryRequest(new QueryBody(
            Filter: QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A"),
            Sort: [new QuerySort("code", SortDirection.Ascending)],
            Page: new QueryPage(10, 0)));

        Validate(request, Source());
    }

    [Fact]
    public void Validate_MissingOrUnknownField_ReportsTheV1FieldError()
    {
        var missing = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("", FilterOperator.Equals, "A")));
        var unknown = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("Missing", FilterOperator.Equals, "A")));

        Assert.Equal(QueryableErrorCodes.MissingFilterField,
            Assert.Throws<KaleidoValidationException>(() => Validate(missing, Source())).Code);
        Assert.Equal(QueryableErrorCodes.InvalidField,
            Assert.Throws<KaleidoValidationException>(() => Validate(unknown, Source())).Code);
    }

    [Fact]
    public void Validate_ContractFieldIdRequiresExactSpelling()
    {
        var request = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("Code", FilterOperator.Equals, "A")));

        Assert.Equal(QueryableErrorCodes.InvalidField,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
    }

    [Fact]
    public void Validate_UnsupportedFilterCapabilityOrOperator_Throws()
    {
        var unfilterable = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("description", FilterOperator.Equals, "A")));
        var unsupported = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("code", FilterOperator.Contains, "A")));

        Assert.Equal(QueryableErrorCodes.FieldNotFilterable,
            Assert.Throws<KaleidoValidationException>(() => Validate(unfilterable, Source())).Code);
        Assert.Equal(QueryableErrorCodes.UnsupportedOperator,
            Assert.Throws<KaleidoValidationException>(() => Validate(unsupported, Source())).Code);
    }

    [Fact]
    public void Validate_UnsupportedRuntimeFilterValue_ThrowsWithoutLoggingTheValue()
    {
        var request = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("code", FilterOperator.Equals, new object())));

        var error = Assert.Throws<KaleidoValidationException>(() => Validate(request, Source()));

        Assert.Equal(QueryableErrorCodes.UnsupportedRuntimeType, error.Code);
        Assert.Contains("System.Object", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_NullFilterValue_IsNotTypeChecked()
    {
        Validate(new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateCondition("code", FilterOperator.Equals, [null]))), Source());
    }

    [Fact]
    public void Validate_EmptyGroupOrInvalidNode_Throws()
    {
        var empty = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateGroup(LogicalOperator.And)));
        var both = new QueryRequest(new QueryBody(Filter: new QueryFilterNode(
            new QueryFilterCondition("code", FilterOperator.Equals, ["A"]),
            new QueryFilterGroup(LogicalOperator.And, [QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A")]))));
        var neither = new QueryRequest(new QueryBody(Filter: new QueryFilterNode(null, null)));

        Assert.Equal(QueryableErrorCodes.EmptyFilterGroup, Assert.Throws<KaleidoValidationException>(() => Validate(empty, Source())).Code);
        Assert.Equal(QueryableErrorCodes.InvalidFilterNode, Assert.Throws<KaleidoValidationException>(() => Validate(both, Source())).Code);
        Assert.Equal(QueryableErrorCodes.InvalidFilterNode, Assert.Throws<KaleidoValidationException>(() => Validate(neither, Source())).Code);
    }

    [Fact]
    public void Validate_ValidNestedGroups_UseTheSameV1Fields()
    {
        var query = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateGroup(
            LogicalOperator.Or,
            QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A"),
            QueryFilterNode.CreateGroup(LogicalOperator.And, QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "B")))));

        Validate(query, Source());
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    public void Validate_FilterDepth_UsesTheDeclaredMaximum(int depth, bool fails)
    {
        var node = QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A");
        for (var index = 0; index < depth; index++)
        {
            node = QueryFilterNode.CreateGroup(LogicalOperator.And, node);
        }

        var request = new QueryRequest(new QueryBody(Filter: node));
        if (fails)
        {
            Assert.Equal(QueryableErrorCodes.FilterDepthExceeded,
                Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
        }
        else
        {
            Validate(request, Source());
        }
    }

    // #519: in-process callers can pass undefined enum values; validation must precede query execution.
    [Fact]
    public void Validate_UndefinedOperatorOrSortDirection_ThrowsCallerErrors()
    {
        var group = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateGroup(
            (LogicalOperator)999, QueryFilterNode.CreateCondition("code", FilterOperator.Equals, "A"))));
        var sort = new QueryRequest(new QueryBody(Sort: [new QuerySort("code", (SortDirection)999)]));

        Assert.Equal(QueryableErrorCodes.InvalidLogicalOperator,
            Assert.Throws<KaleidoValidationException>(() => Validate(group, Source())).Code);
        Assert.Equal(QueryableErrorCodes.InvalidSortDirection,
            Assert.Throws<KaleidoValidationException>(() => Validate(sort, Source())).Code);
    }

    [Fact]
    public void Validate_SortMustBeDeclaredInThatDirectionAndNotRepeated()
    {
        var wrongField = new QueryRequest(new QueryBody(Sort: [new QuerySort("description", SortDirection.Ascending)]));
        var duplicate = new QueryRequest(new QueryBody(Sort:
            [new QuerySort("code", SortDirection.Ascending), new QuerySort("code", SortDirection.Descending)]));
        var wrongDirection = new QueryRequest(new QueryBody(Sort: [new QuerySort("code", SortDirection.Descending)]));
        var source = Source() with { Fields = [Field("code", filter: true, sort: true, directions: ["ascending"]), Field("description", search: true)] };

        Assert.Equal(QueryableErrorCodes.FieldNotSortable,
            Assert.Throws<KaleidoValidationException>(() => Validate(wrongField, Source())).Code);
        Assert.Equal(QueryableErrorCodes.DuplicateSortField,
            Assert.Throws<KaleidoValidationException>(() => Validate(duplicate, Source())).Code);
        Assert.Equal(QueryableErrorCodes.FieldNotSortable,
            Assert.Throws<KaleidoValidationException>(() => Validate(wrongDirection, source)).Code);
    }

    [Fact]
    public void Validate_SearchRequiresAnAdvertisedFieldUnlessBlank()
    {
        var source = Source() with { Fields = [Field("code", filter: true, sort: true)] };

        Assert.Equal(QueryableErrorCodes.FieldNotSearchable,
            Assert.Throws<KaleidoValidationException>(() => Validate(new QueryRequest(new QueryBody(SearchText: "abc")), source)).Code);
        Validate(new QueryRequest(new QueryBody(SearchText: " ")), source);
    }

    [Fact]
    public void Validate_PagingUsesSelectedViewNotSourceSettings()
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(25, 0)));
        var source = Source();

        Assert.Equal(QueryableErrorCodes.InvalidPageSize,
            Assert.Throws<KaleidoValidationException>(() => Sut.Validate(request, source, View())).Code);
        Assert.Equal(QueryableErrorCodes.PagingNotSupported,
            Assert.Throws<KaleidoValidationException>(() => Sut.Validate(request, source, View() with { Paging = null })).Code);
        Sut.Validate(request, source, view: null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_PageSizeMustBePositive(int size)
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(size, 0)));

        Assert.Equal(QueryableErrorCodes.InvalidPageSize,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
    }

    [Fact]
    public void Validate_NegativeOffset_IsRejected()
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(10, -1)));

        Assert.Equal(QueryableErrorCodes.InvalidPageOffset,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
    }

    [Fact]
    public void Validate_V1RequirednessOverridesAnAttributeFreeParametersType()
    {
        var request = new QueryRequest<OptionalParameters>(ViewParameters: null);
        var required = Parameter("state", required: true);
        var source = Source() with { Parameters = [required] };
        var evaluator = new Mock<IRegistryV1ValueEvaluator>();
        evaluator.Setup(x => x.Validate(required, null, false, It.IsAny<IRegistryV1ValueReader>()))
            .Returns([new RegistryV1ValueViolation("state", RegistryV1ViolationKind.Required)]);

        var error = Assert.Throws<KaleidoValidationException>(() => CreateSut(evaluator.Object).Validate(request, source, view: null));

        Assert.Equal(QueryableErrorCodes.MissingParameter, error.Code);
        Assert.Contains("state", error.Message, StringComparison.Ordinal);
        evaluator.Verify(x => x.Validate(required, null, false, It.IsAny<IRegistryV1ValueReader>()), Times.Once);
    }

    [Fact]
    public void Validate_RequiredAttributeDoesNotOverrideV1Optionality()
    {
        var request = new QueryRequest<ScopedParameters>(ViewParameters: null);
        var source = Source() with { Parameters = [Parameter("processId", required: false)] };

        Sut.Validate(request, source, view: null);
    }

    [Fact]
    public void Validate_ExplicitNullUsesV1NullabilityNotRequiredAttribute()
    {
        var request = new QueryRequest<ScopedParameters>(new ScopedParameters { ProcessId = null });
        var source = Source() with { Parameters = [Parameter("processId", required: true)] };
        var evaluator = new Mock<IRegistryV1ValueEvaluator>();
        evaluator.Setup(x => x.Validate(source.Parameters[0], null, true, It.IsAny<IRegistryV1ValueReader>()))
            .Returns([new RegistryV1ValueViolation("processId", RegistryV1ViolationKind.Null)]);

        var error = Assert.Throws<KaleidoValidationException>(() => CreateSut(evaluator.Object).Validate(request, source, view: null));

        Assert.Equal(QueryableErrorCodes.InvalidParameterValue, error.Code);
    }

    [Fact]
    public void Validate_SuppliedValueIsCheckedAgainstTheSamePublishedV1Definition()
    {
        var request = new QueryRequest<ScopedParameters>(new ScopedParameters { ProcessId = Guid.NewGuid(), Limit = 500 });
        var limit = Parameter("limit", required: false) with { Schema = new ValueSchema { Type = "integer", Minimum = 1, Maximum = 100 } };
        var source = Source() with { Parameters = [limit] };
        var evaluator = new Mock<IRegistryV1ValueEvaluator>();
        evaluator.Setup(x => x.Validate(limit, 500, true, It.IsAny<IRegistryV1ValueReader>()))
            .Returns([new RegistryV1ValueViolation("limit", RegistryV1ViolationKind.Range)]);

        var error = Assert.Throws<KaleidoValidationException>(() => CreateSut(evaluator.Object).Validate(request, source, view: null));

        Assert.Equal(QueryableErrorCodes.InvalidParameterValue, error.Code);
        evaluator.Verify(x => x.Validate(limit, 500, true, It.IsAny<IRegistryV1ValueReader>()), Times.Once);
    }

    [Theory]
    [InlineData((int)RegistryV1ViolationKind.Required, QueryableErrorCodes.MissingParameter)]
    [InlineData((int)RegistryV1ViolationKind.Null, QueryableErrorCodes.InvalidParameterValue)]
    [InlineData((int)RegistryV1ViolationKind.Type, QueryableErrorCodes.InvalidParameterValue)]
    [InlineData((int)RegistryV1ViolationKind.Length, QueryableErrorCodes.InvalidParameterValue)]
    [InlineData((int)RegistryV1ViolationKind.Range, QueryableErrorCodes.InvalidParameterValue)]
    [InlineData((int)RegistryV1ViolationKind.Count, QueryableErrorCodes.InvalidParameterValue)]
    [InlineData((int)RegistryV1ViolationKind.Choice, QueryableErrorCodes.InvalidParameterValue)]
    public void Validate_MapsSharedV1ValueViolationsToQueryableErrors(int kindId, string code)
    {
        var request = new QueryRequest<OptionalParameters>(new OptionalParameters { State = "open" });
        var value = Parameter("state", required: false);
        var source = Source() with { Parameters = [value] };
        var evaluator = new Mock<IRegistryV1ValueEvaluator>();
        evaluator.Setup(x => x.Validate(value, "open", true, It.IsAny<IRegistryV1ValueReader>()))
            .Returns([new RegistryV1ValueViolation("state", (RegistryV1ViolationKind)kindId)]);

        var error = Assert.Throws<KaleidoValidationException>(() => CreateSut(evaluator.Object).Validate(request, source, view: null));

        Assert.Equal(code, error.Code);
        Assert.Contains("state", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ViewParametersOverrideDirectSourceParameters()
    {
        var request = new QueryRequest<OptionalParameters>(ViewParameters: null);
        var source = Source() with { Parameters = [Parameter("state", required: true)] };
        var view = View() with { Parameters = [Parameter("state", required: false)] };
        var evaluator = new Mock<IRegistryV1ValueEvaluator>();
        evaluator.Setup(x => x.Validate(view.Parameters[0], null, false, It.IsAny<IRegistryV1ValueReader>())).Returns([]);

        CreateSut(evaluator.Object).Validate(request, source, view);

        evaluator.Verify(x => x.Validate(view.Parameters[0], null, false, It.IsAny<IRegistryV1ValueReader>()), Times.Once);
        evaluator.Verify(x => x.Validate(source.Parameters[0], It.IsAny<object?>(), It.IsAny<bool>(), It.IsAny<IRegistryV1ValueReader>()), Times.Never);
    }

    [Fact]
    public void Validate_WhenTheParameterRecordIsSupplied_PassesItsClrValueAndReader()
    {
        var request = new QueryRequest<OptionalParameters>(new OptionalParameters { State = "open" });
        var value = Parameter("state", required: true);
        var source = Source() with { Parameters = [value] };
        var evaluator = new Mock<IRegistryV1ValueEvaluator>();
        evaluator.Setup(x => x.Validate(value, "open", true, It.IsAny<IRegistryV1ValueReader>())).Returns([]);

        CreateSut(evaluator.Object).Validate(request, source, view: null);

        evaluator.Verify(x => x.Validate(value, "open", true, It.IsAny<IRegistryV1ValueReader>()), Times.Once);
    }

    [Fact]
    public void Validate_AFilterChildUsesTheSameV1OperatorRules()
    {
        var request = new QueryRequest(new QueryBody(Filter: QueryFilterNode.CreateGroup(
            LogicalOperator.And, QueryFilterNode.CreateCondition("description", FilterOperator.Equals, "A"))));

        Assert.Equal(QueryableErrorCodes.FieldNotFilterable,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
    }

    [Fact]
    public void Validate_NonexistentSortFieldIsRejectedEvenWhenDirectionIsValid()
    {
        var request = new QueryRequest(new QueryBody(Sort: [new QuerySort("missing", SortDirection.Ascending)]));

        Assert.Equal(QueryableErrorCodes.InvalidField,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
    }

    [Fact]
    public void Validate_PageIsNotInferredFromAnUnpageableSource()
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(null, null)));

        Assert.Equal(QueryableErrorCodes.PagingNotSupported,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source() with { Paging = null })).Code);
    }

    [Fact]
    public void Validate_PageSizeAboveTheV1MaximumIsRejected()
    {
        var request = new QueryRequest(new QueryBody(Page: new QueryPage(101, 0)));

        Assert.Equal(QueryableErrorCodes.InvalidPageSize,
            Assert.Throws<KaleidoValidationException>(() => Validate(request, Source())).Code);
    }

    [Fact]
    public void Validate_UnknownCustomAttributeIsNotRunBehindV1()
    {
        var request = new QueryRequest<CustomParameters>(new CustomParameters { Code = "x" });
        var source = Source() with { Parameters = [Parameter("code", required: false)] };

        Sut.Validate(request, source, view: null);
    }

    [Fact]
    public void Validate_AbsentOptionalRecordAndNullArguments_AreHandled()
    {
        Sut.Validate(new QueryRequest<OptionalParameters>(ViewParameters: null), Source(), view: null);
        Assert.Equal("request", Assert.Throws<ArgumentNullException>(() => Sut.Validate(null!, Source(), null)).ParamName);
        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => Sut.Validate(new QueryRequest(), null!, null)).ParamName);
    }

    private void Validate(IQueryRequest request, QueryableDefinition source) => Sut.Validate(request, source, view: null);

    private static QueryableDefinition Source() => new()
    {
        Id = "TestSource",
        Fields = [Field("code", filter: true, sort: true), Field("description", search: true)],
        Paging = Paging(25, 100),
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
        bool filter = false,
        bool search = false,
        bool sort = false,
        IReadOnlyList<string>? directions = null) =>
        new()
        {
            Id = id,
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
            Capabilities = new FieldCapabilities
            {
                Filter = filter ? new FilterCapability { Operators = ["equals"] } : null,
                Search = search ? new SearchCapability { Priority = 1, Match = "contains" } : null,
                Sort = sort ? new SortCapability { Directions = directions ?? ["ascending", "descending"] } : null,
            },
        };

    private static ValueDefinition Parameter(string id, bool required) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = required, Nullable = false },
        Schema = new ValueSchema { Type = "string" },
    };

    private sealed class ScopedParameters : IQueryParameters
    {
        [System.ComponentModel.DataAnnotations.Required]
        public Guid? ProcessId { get; init; }

        [System.ComponentModel.DataAnnotations.Range(1, 100)]
        public int Limit { get; init; } = 10;
    }

    private sealed class OptionalParameters : IQueryParameters
    {
        public string? State { get; init; }
    }

    private sealed class CustomParameters : IQueryParameters
    {
        [SilentFailure]
        public string? Code { get; init; }
    }

    [AttributeUsage(AttributeTargets.Property)]
    private sealed class SilentFailureAttribute : System.ComponentModel.DataAnnotations.ValidationAttribute
    {
        protected override System.ComponentModel.DataAnnotations.ValidationResult? IsValid(
            object? value, System.ComponentModel.DataAnnotations.ValidationContext validationContext) => new(null);
    }
}

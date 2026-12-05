using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Queryable.Registry.UnitTests;

public sealed class QueryableV1RegistryContributorTests : Kaleido.UnitTests.SutFixture
{
    private static QueryableV1RegistryContributor CreateSut(
        IQuerySourceRegistry sources,
        IQueryViewRegistry views,
        global::Kaleido.Registry.IRegistryV1ValueProjector projector,
        global::Kaleido.Registry.AuthorizationMetadata? defaultAuthorization = null) =>
        new(sources, views, new KaleidoServiceOptions { ServiceName = "member", ServiceVersion = "1" },
            projector, defaultAuthorization ?? global::Kaleido.Registry.AuthorizationMetadata.Unspecified);

    [Fact]
    public void Queryables_UseV1DefinitionsForSourceAndIndependentView()
    {
        var sources = Sources(Source(typeof(TestSource)));
        var views = Views(View(typeof(TestSource), typeof(TestView)));
        var projector = Projector();

        var catalog = CreateSut(sources.Object, views.Object, projector.Object);
        var query = Assert.Single(catalog.Queryables());

        Assert.Equal(nameof(TestSource), query.Id);
        Assert.Equal("Members", query.DisplayName);
        Assert.Equal("Test members", query.Description);
        Assert.Equal("Test data", query.DataSourceDescription);
        var field = Assert.Single(query.Fields);
        Assert.Equal("name", field.Id);
        var capabilities = Assert.IsType<FieldCapabilities>(field.Capabilities);
        Assert.Equal(["equals", "notEquals"], capabilities.Filter?.Operators);
        Assert.Equal((1, "startsWith"), (capabilities.Search?.Priority, capabilities.Search?.Match));
        Assert.Equal(["ascending", "descending"], capabilities.Sort?.Directions);
        Assert.Equal("term", Assert.Single(query.Parameters).Id);
        Assert.Equal(nameof(TestParameters.Term), catalog.Parameter(typeof(TestParameters), "term").Name);
        Assert.Equal(new global::Kaleido.Registry.RegistryV1Value("A", Supplied: true),
            catalog.Read(new TestParameters { Term = "A" }, "term"));
        Assert.Null(query.Paging);
        Assert.Equal("source-policy", Assert.Single(query.Access!.Requirements, x => x.Type == "policy-reference").Values.Single());
        Assert.Contains("id", Assert.IsAssignableFrom<IReadOnlyDictionary<string, ValueDefinition>>(query.Result?.ItemSchema.Properties).Keys);
        var publishedView = Assert.Single(query.Views);
        Assert.Equal(nameof(TestView), publishedView.Id);
        Assert.Same(publishedView, catalog.View(typeof(TestView)));
        Assert.Equal("view-policy", Assert.Single(publishedView.Access!.Requirements, x => x.Type == "policy-reference").Values.Single());
        Assert.Equal("term", Assert.Single(publishedView.Parameters).Id);
        var paging = Assert.IsType<PagingDefinition>(publishedView.Paging);
        Assert.Equal((5, 50, "name"), (paging.DefaultPageSize, paging.MaximumPageSize, Assert.Single(paging.DefaultSort).Field));
        projector.Verify(x => x.Describe(It.IsAny<PropertyInfo>()), Times.Exactly(3));
    }

    [Fact]
    public void Queryables_AreComputedOnceAndGroupedBySource()
    {
        var sources = Sources(Source(typeof(TestSource)), Source(typeof(OtherSource)));
        var views = Views(View(typeof(OtherSource), typeof(OtherView)),
            View(typeof(TestSource), typeof(SecondView)), View(typeof(TestSource), typeof(TestView)));
        var projector = Projector();

        var catalog = CreateSut(sources.Object, views.Object, projector.Object);
        var published = catalog.Queryables();

        Assert.Same(published, catalog.Queryables());
        Assert.Equal([nameof(OtherSource), nameof(TestSource)], published.Select(x => x.Id));
        Assert.Equal([nameof(SecondView), nameof(TestView)], published[1].Views.Select(x => x.Id));
        Assert.Equal(nameof(OtherView), Assert.Single(published[0].Views).Id);
        sources.VerifyGet(x => x.Registrations, Times.Once);
        views.VerifyGet(x => x.Registrations, Times.Once);
    }

    [Fact]
    public void ExecutionBinding_ResolvesTheSameV1DefinitionAndCanonicalClrMember()
    {
        var catalog = CreateSut(Sources(Source(typeof(TestSource))).Object, Views().Object, Projector().Object);
        var definition = Assert.Single(catalog.Queryables());

        Assert.Same(definition, catalog.Source(typeof(TestSource)));
        Assert.Equal(nameof(TestContext.Name), catalog.Field(typeof(TestContext), "name").Name);
        Assert.Throws<KaleidoFrameworkException>(() => catalog.Field(typeof(TestContext), "Name"));
    }

    [Fact]
    public void ExecutionBinding_ResolvesNestedMembersInDeclaredSequenceAndMapTypes()
    {
        var array = new ValueDefinition
        {
            Id = "items",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "array", Items = NestedSchema() },
        };
        var map = new ValueDefinition
        {
            Id = "byCode",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "object", AdditionalProperties = NestedSchema() },
        };
        var projector = Projector();
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == nameof(NestedParameters.Items)))).Returns(array);
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == nameof(NestedParameters.ByCode)))).Returns(map);
        var source = Source(typeof(TestSource)) with { ParametersType = typeof(NestedParameters) };
        var catalog = CreateSut(Sources(source).Object, Views().Object, projector.Object);
        var nested = new NestedValue { Code = "A" };
        var parameters = new NestedParameters
        {
            Items = [nested],
            ByCode = new Dictionary<string, NestedValue> { ["a"] = nested },
        };

        Assert.Equal(nameof(NestedParameters.Items), catalog.Parameter(typeof(NestedParameters), "items").Name);
        Assert.Equal(nameof(NestedParameters.ByCode), catalog.Parameter(typeof(NestedParameters), "byCode").Name);
        Assert.Equal(new global::Kaleido.Registry.RegistryV1Value("A", Supplied: true), catalog.Read(nested, "code"));
        Assert.Same(parameters.Items, catalog.Read(parameters, "items").Value);
    }

    [Fact]
    public void Queryables_ViewWithoutOwnAccess_UsesThePublishedSourceAccess()
    {
        var catalog = CreateSut(Sources(Source(typeof(TestSource))).Object,
            Views(View(typeof(TestSource), typeof(InheritingView))).Object, Projector().Object);
        var source = Assert.Single(catalog.Queryables());
        var access = Assert.IsType<AccessDefinition>(Assert.Single(source.Views).Access);

        Assert.Equal(source.Access?.Mode, access.Mode);
        Assert.Equal("source-policy", Assert.Single(access.Requirements, x => x.Type == "policy-reference").Values.Single());
    }

    [Fact]
    public void Queryables_UnspecifiedSourceInheritsServiceAuthorization()
    {
        var defaultAuthorization = new global::Kaleido.Registry.AuthorizationMetadata("default-policy", ["reader"]);
        var source = Assert.Single(CreateSut(Sources(Source(typeof(OtherSource))).Object, Views().Object,
            Projector().Object, defaultAuthorization).Queryables());

        Assert.Equal("default-policy", Assert.Single(source.Access!.Requirements, x => x.Type == "policy-reference").Values.Single());
        Assert.Equal(["reader"], Assert.Single(source.Access.Requirements, x => x.Type == "role").Values);
    }

    [Fact]
    public void Queryables_PageableSourceAndViewKeepTheirOwnDefaultSort()
    {
        var catalog = CreateSut(Sources(Source(typeof(PagedSource))).Object,
            Views(View(typeof(PagedSource), typeof(TestView))).Object, Projector().Object);
        var source = Assert.Single(catalog.Queryables());
        var view = Assert.Single(source.Views);

        Assert.Equal((20, 80, "name"),
            (source.Paging?.DefaultPageSize, source.Paging?.MaximumPageSize, Assert.Single(source.Paging?.DefaultSort ?? []).Field));
        Assert.Equal((5, 50, "name"),
            (view.Paging?.DefaultPageSize, view.Paging?.MaximumPageSize, Assert.Single(view.Paging?.DefaultSort ?? []).Field));
    }

    [Fact]
    public void Queryables_PageableDelegatedSourceHasNoLocalDefaultSort()
    {
        var source = Source(typeof(PagedDelegatedSource)) with { Kind = QuerySourceKind.Delegated };

        var published = Assert.Single(CreateSut(Sources(source).Object, Views().Object, Projector().Object).Queryables());

        Assert.Equal(5, published.Paging?.DefaultPageSize);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<SortDefinition>>(published.Paging?.DefaultSort));
    }

    [Theory]
    [InlineData(typeof(UnsortedSource), "must define a DefaultSortField")]
    [InlineData(typeof(MissingSortSource), "does not exist")]
    [InlineData(typeof(NotSortableSource), "not marked as sortable")]
    public void Queryables_InvalidSourceDefaultSortFailsAtPublication(Type sourceType, string message)
    {
        var source = Source(sourceType) with { QueryContextType = typeof(InvalidSortContext) };

        var error = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateSut(Sources(source).Object, Views().Object, Projector().Object));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(UnsortedView), "must define a DefaultSortField")]
    [InlineData(typeof(NotSortableView), "not marked as sortable")]
    public void Queryables_InvalidViewDefaultSortFailsAtPublication(Type viewType, string message)
    {
        var source = Source(typeof(TestSource)) with { QueryContextType = typeof(InvalidSortContext) };
        var view = View(typeof(TestSource), viewType) with { QueryContextType = typeof(InvalidSortContext) };

        var error = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateSut(Sources(source).Object, Views(view).Object, Projector().Object));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Queryables_AnExplicitSourceAuthorizationOverridesTheDefault()
    {
        var defaultAuthorization = new global::Kaleido.Registry.AuthorizationMetadata("default-policy", ["radiology"]);
        var published = Assert.Single(CreateSut(Sources(Source(typeof(TestSource))).Object,
            Views().Object, Projector().Object, defaultAuthorization).Queryables());

        Assert.Equal("source-policy", Assert.Single(published.Access?.Requirements ?? [], x => x.Type == "policy-reference").Values.Single());
        Assert.DoesNotContain(published.Access?.Requirements ?? [], requirement =>
            requirement.Type == "role" && requirement.Values.Contains("radiology"));
    }

    [Fact]
    public void Queryables_InvalidFilterOperatorFailsBeforePublication()
    {
        var source = Source(typeof(TestSource)) with { QueryContextType = typeof(InvalidFilterContext) };

        var error = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateSut(Sources(source).Object, Views().Object, Projector().Object));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains(nameof(InvalidFilterContext.Number), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Queryables_RejectMissingSourceRegistration()
    {
        var catalog = Views(View(typeof(TestSource), typeof(TestView)));

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut(Sources().Object, catalog.Object, Projector().Object));
    }

    [Fact]
    public void Queryables_SourceAndViewPublishIndependentParametersResultsAndPaging()
    {
        var source = Source(typeof(PagedSource)) with { ParametersType = typeof(TestParameters) };
        var view = View(typeof(PagedSource), typeof(SecondView)) with
        {
            ViewParametersType = typeof(ViewParameters),
            ViewType = typeof(ViewResult),
        };
        var projector = Projector();
        projector.Setup(x => x.DescribeType(typeof(ViewResult), "item")).Returns(new ValueDefinition
        {
            Id = "item",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema
            {
                Type = "object",
                Properties = new Dictionary<string, ValueDefinition>
                {
                    ["summary"] = new ValueDefinition
                    {
                        Id = "summary",
                        Presence = new PresenceDefinition { Required = true, Nullable = false },
                        Schema = new ValueSchema { Type = "string" },
                    },
                },
            },
        });

        var catalog = CreateSut(Sources(source).Object, Views(view).Object, projector.Object);
        var published = Assert.Single(catalog.Queryables());
        var publishedView = Assert.Single(published.Views);

        Assert.Equal("collection", published.Result?.Kind);
        Assert.Equal("collection", publishedView.Result.Kind);
        Assert.Equal(["id"], published.Result?.ItemSchema.Properties?.Keys);
        Assert.Equal(["summary"], publishedView.Result.ItemSchema.Properties?.Keys);
        Assert.Equal("term", Assert.Single(published.Parameters).Id);
        Assert.Equal("region", Assert.Single(publishedView.Parameters).Id);
        Assert.Equal(nameof(ViewParameters.Region), catalog.Parameter(typeof(ViewParameters), "region").Name);
        Assert.Equal((20, 80), (published.Paging?.DefaultPageSize, published.Paging?.MaximumPageSize));
        Assert.Null(publishedView.Paging);
        projector.Verify(x => x.DescribeType(typeof(TestResult), "item"), Times.Once);
        projector.Verify(x => x.DescribeType(typeof(ViewResult), "item"), Times.Once);
    }

    [Fact]
    public void Queryables_ViewParametersAndPagingDoNotLeakToDirectSource()
    {
        var catalog = CreateSut(Sources(Source(typeof(TestSource)) with { ParametersType = typeof(EmptyQueryViewParameters) }).Object,
            Views(View(typeof(TestSource), typeof(TestView)) with { ViewParametersType = typeof(ViewParameters) }).Object,
            Projector().Object);
        var published = Assert.Single(catalog.Queryables());

        Assert.Empty(published.Parameters);
        Assert.Null(published.Paging);
        Assert.Equal("region", Assert.Single(Assert.Single(published.Views).Parameters).Id);
        Assert.NotNull(Assert.Single(published.Views).Paging);
        Assert.Throws<KaleidoFrameworkException>(() => catalog.Parameter(typeof(EmptyQueryViewParameters), "region"));
    }

    [Fact]
    public void Queryables_UnspecifiedAccessAndInheritedDefaultRemainDistinctFromDeclaredViewAccess()
    {
        var defaults = new global::Kaleido.Registry.AuthorizationMetadata("default-policy", ["reader"]);
        var catalog = CreateSut(Sources(Source(typeof(OtherSource))).Object,
            Views(View(typeof(OtherSource), typeof(InheritingView)), View(typeof(OtherSource), typeof(TestView))).Object,
            Projector().Object, defaults);
        var source = Assert.Single(catalog.Queryables());
        var inherited = Assert.Single(source.Views, x => x.Id == nameof(InheritingView));
        var declared = Assert.Single(source.Views, x => x.Id == nameof(TestView));

        Assert.Equal(source.Access?.Mode, inherited.Access?.Mode);
        Assert.Equal(source.Access?.Requirements.SelectMany(x => x.Values), inherited.Access?.Requirements.SelectMany(x => x.Values));
        Assert.Equal("restricted", inherited.Access?.Mode);
        Assert.Equal("member", Assert.Single(inherited.Access!.Requirements, x => x.Type == "policy-reference").Namespace);
        Assert.Equal("default-policy", Assert.Single(inherited.Access.Requirements, x => x.Type == "policy-reference").Values.Single());
        Assert.Equal("view-policy", Assert.Single(declared.Access!.Requirements, x => x.Type == "policy-reference").Values.Single());
        Assert.DoesNotContain(declared.Access.Requirements, x => x.Type == "policy-reference" && x.Values.Contains("default-policy"));
    }

    [Fact]
    public void Queryables_UnspecifiedAuthorizationPublishesNoRequirements()
    {
        var source = Assert.Single(CreateSut(Sources(Source(typeof(OtherSource))).Object, Views().Object, Projector().Object).Queryables());

        Assert.Equal("unspecified", source.Access?.Mode);
        Assert.Empty(source.Access!.Requirements);
    }

    [Fact]
    public void Queryables_FieldCapabilitiesPreserveProjectedClassificationAndLeaveUndeclaredOperationsAbsent()
    {
        var projector = Projector();
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == nameof(CapabilityContext.Code)))).Returns(new ValueDefinition
        {
            Id = "code",
            Presence = new PresenceDefinition { Required = true, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
            Classifications = [new ClassificationDefinition { Namespace = "medical", Code = "sensitive" }],
        });
        var source = Source(typeof(OtherSource)) with { QueryContextType = typeof(CapabilityContext) };

        var published = Assert.Single(CreateSut(Sources(source).Object, Views().Object, projector.Object).Queryables());
        var code = Assert.Single(published.Fields, x => x.Id == "code");
        var plain = Assert.Single(published.Fields, x => x.Id == "plain");

        Assert.Equal(("medical", "sensitive"), (Assert.Single(code.Classifications).Namespace, Assert.Single(code.Classifications).Code));
        Assert.True(code.Presence.Required);
        Assert.Equal(["contains", "endsWith"], code.Capabilities?.Filter?.Operators);
        Assert.Null(code.Capabilities?.Search);
        Assert.Null(code.Capabilities?.Sort);
        Assert.Null(plain.Capabilities);
    }

    [Fact]
    public void Queryables_SearchMatchModesAreProjectedForEachDeclaredField()
    {
        var source = Source(typeof(OtherSource)) with { QueryContextType = typeof(SearchContext) };

        var published = Assert.Single(CreateSut(Sources(source).Object, Views().Object, Projector().Object).Queryables());

        Assert.Equal(["exact", "contains", "endsWith"], published.Fields.Select(x => x.Capabilities?.Search?.Match));
        Assert.All(published.Fields, field => Assert.Null(field.Capabilities?.Filter));
        Assert.All(published.Fields, field => Assert.Null(field.Capabilities?.Sort));
    }

    [Theory]
    [InlineData(FilterOperator.Equals, "equals")]
    [InlineData(FilterOperator.NotEquals, "notEquals")]
    [InlineData(FilterOperator.GreaterThan, "greaterThan")]
    [InlineData(FilterOperator.LessThan, "lessThan")]
    [InlineData(FilterOperator.GreaterThanOrEqual, "greaterThanOrEqual")]
    [InlineData(FilterOperator.LessThanOrEqual, "lessThanOrEqual")]
    [InlineData(FilterOperator.Contains, "contains")]
    [InlineData(FilterOperator.NotContains, "notContains")]
    [InlineData(FilterOperator.StartsWith, "startsWith")]
    [InlineData(FilterOperator.EndsWith, "endsWith")]
    [InlineData(FilterOperator.In, "in")]
    [InlineData(FilterOperator.NotIn, "notIn")]
    [InlineData(FilterOperator.Between, "between")]
    [InlineData(FilterOperator.NotBetween, "notBetween")]
    [InlineData(FilterOperator.IsNull, "isNull")]
    [InlineData(FilterOperator.IsNotNull, "isNotNull")]
    [InlineData(FilterOperator.IsTrue, "isTrue")]
    [InlineData(FilterOperator.IsFalse, "isFalse")]
    public void OperatorToken_MapsDeclaredOperatorsToV1Tokens(FilterOperator op, string token) =>
        Assert.Equal(token, QueryableV1RegistryContributor.OperatorToken(op));

    [Fact]
    public void OperatorToken_UnknownOperatorFailsClosed()
    {
        var error = Assert.Throws<KaleidoConfigurationException>(() => QueryableV1RegistryContributor.OperatorToken((FilterOperator)int.MaxValue));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
    }

    [Theory]
    [InlineData(typeof(BareSource), null)]
    [InlineData(typeof(TestSource), typeof(BareView))]
    public void Queryables_MissingAuthoringAttributeFailsDuringConstruction(Type sourceType, Type? viewType)
    {
        var source = Source(sourceType);
        var views = viewType is null ? Views() : Views(View(sourceType, viewType));

        var error = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(Sources(source).Object, views.Object, Projector().Object));

        Assert.Equal(QueryableErrorCodes.MissingAttribute, error.Code);
    }

    [Fact]
    public void Queryables_RejectViewOfDelegatedSourceBeforePublication()
    {
        var delegated = Source(typeof(TestSource)) with { Kind = QuerySourceKind.Delegated };

        var error = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(Sources(delegated).Object,
            Views(View(typeof(TestSource), typeof(TestView))).Object, Projector().Object));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
    }

    [Fact]
    public void Queryables_EmptyRegistrationPublishesAnEmptyStableCatalog()
    {
        var catalog = CreateSut(Sources().Object, Views().Object, Projector().Object);

        Assert.Empty(catalog.Queryables());
        Assert.Same(catalog.Queryables(), catalog.Queryables());
        Assert.Throws<KaleidoFrameworkException>(() => catalog.Source(typeof(TestSource)));
        Assert.Throws<KaleidoFrameworkException>(() => catalog.View(typeof(TestView)));
    }

    [Fact]
    public void Queryables_ProjectorFieldWithoutClrMemberFailsClosedAtStartup()
    {
        var projector = Projector();
        projector.Setup(x => x.Describe(It.IsAny<PropertyInfo>())).Returns(new ValueDefinition
        {
            Id = "unknown",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        });

        var error = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(Sources(Source(typeof(TestSource))).Object,
            Views().Object, projector.Object));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains("unknown", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(MalformedParameters.Items), "array schema needs a CLR sequence")]
    [InlineData(nameof(MalformedParameters.ByCode), "map schema needs a CLR dictionary")]
    public void Queryables_ProjectorNestedShapeWithoutCompatibleClrContainerFailsClosed(string member, string message)
    {
        var projector = Projector();
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == member))).Returns(new ValueDefinition
        {
            Id = global::Kaleido.Registry.RegistryV1ValueProjector.Name(member),
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = member == nameof(MalformedParameters.Items)
                ? new ValueSchema { Type = "array", Items = NestedSchema() }
                : new ValueSchema { Type = "object", AdditionalProperties = NestedSchema() },
        });
        var source = Source(typeof(TestSource)) with { ParametersType = typeof(MalformedParameters) };

        var error = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(Sources(source).Object, Views().Object, projector.Object));

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private static Mock<IQuerySourceRegistry> Sources(params QuerySourceRegistration[] registrations)
    {
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns(registrations);
        return sources;
    }

    private static Mock<IQueryViewRegistry> Views(params QueryViewRegistration[] registrations)
    {
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns(registrations);
        return views;
    }

    private static QuerySourceRegistration Source(Type type) =>
        new(type, typeof(TestContext), typeof(TestResult), typeof(TestParameters), QuerySourceKind.Local);

    private static QueryViewRegistration View(Type source, Type viewType) =>
        new(viewType, typeof(TestResult), typeof(TestParameters), source, typeof(TestContext));

    private static Mock<global::Kaleido.Registry.IRegistryV1ValueProjector> Projector()
    {
        var projector = new Mock<global::Kaleido.Registry.IRegistryV1ValueProjector>();
        projector.Setup(x => x.Describe(It.IsAny<PropertyInfo>())).Returns((PropertyInfo property) => new ValueDefinition
        {
            Id = global::Kaleido.Registry.RegistryV1ValueProjector.Name(property.Name),
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        });
        projector.Setup(x => x.DescribeType(typeof(TestResult), "item")).Returns(new ValueDefinition
        {
            Id = "item",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema
            {
                Type = "object",
                Properties = new Dictionary<string, ValueDefinition>
                {
                    ["id"] = new ValueDefinition
                    {
                        Id = "id",
                        Presence = new PresenceDefinition { Required = true, Nullable = false },
                        Schema = new ValueSchema { Type = "string" },
                    },
                },
            },
        });
        return projector;
    }

    private static ValueSchema NestedSchema() => new()
    {
        Type = "object",
        Properties = new Dictionary<string, ValueDefinition>
        {
            ["code"] = new ValueDefinition
            {
                Id = "code",
                Presence = new PresenceDefinition { Required = true, Nullable = false },
                Schema = new ValueSchema { Type = "string" },
            },
        },
    };

    private sealed record MalformedParameters
    {
        public int Items { get; init; }
        public int ByCode { get; init; }
    }

    private sealed record ViewParameters
    {
        public string Region { get; init; } = string.Empty;
    }

    private sealed record ViewResult
    {
        public string Summary { get; init; } = string.Empty;
    }

    private sealed record SearchContext
    {
        [Searchable(MatchMode = MatchMode.Exact)]
        public string Exact { get; init; } = string.Empty;

        [Searchable(MatchMode = MatchMode.Contains)]
        public string Contains { get; init; } = string.Empty;

        [Searchable(MatchMode = MatchMode.EndsWith)]
        public string EndsWith { get; init; } = string.Empty;
    }

    private sealed record CapabilityContext
    {
        [Filterable(FilterOperator.Contains, FilterOperator.EndsWith)]
        public string Code { get; init; } = string.Empty;

        public string Plain { get; init; } = string.Empty;
    }

    private sealed class BareSource;

    private sealed class BareView;

    private sealed record NestedValue
    {
        public string Code { get; init; } = string.Empty;
    }

    private sealed record NestedParameters
    {
        public IEnumerable<NestedValue> Items { get; init; } = [];
        public IReadOnlyDictionary<string, NestedValue> ByCode { get; init; } = new Dictionary<string, NestedValue>();
    }

    private sealed record InvalidSortContext
    {
        public string Name { get; init; } = string.Empty;
    }

    private sealed record InvalidFilterContext
    {
        [Filterable(FilterOperator.Contains)]
        public int Number { get; init; }
    }

    [QuerySource(DisplayName = "Paged", Description = "Paged test members", DefaultSortField = nameof(TestContext.Name))]
    [Pageable(DefaultSize = 20, MaxSize = 80)]
    private sealed class PagedSource;

    [QuerySource(DisplayName = "Delegated", Description = "Delegated test members")]
    [Pageable(DefaultSize = 5, MaxSize = 10)]
    private sealed class PagedDelegatedSource;

    [QuerySource(DisplayName = "Unsorted", Description = "Unsorted source")]
    [Pageable(DefaultSize = 5, MaxSize = 10)]
    private sealed class UnsortedSource;

    [QuerySource(DisplayName = "Missing", Description = "Missing sort source", DefaultSortField = "missing")]
    [Pageable(DefaultSize = 5, MaxSize = 10)]
    private sealed class MissingSortSource;

    [QuerySource(DisplayName = "Unsortable", Description = "Unsortable source", DefaultSortField = nameof(InvalidSortContext.Name))]
    [Pageable(DefaultSize = 5, MaxSize = 10)]
    private sealed class NotSortableSource;

    [QueryView(DisplayName = "Unsorted", Description = "Unsorted view")]
    [Pageable(DefaultSize = 5, MaxSize = 10)]
    private sealed class UnsortedView;

    [QueryView(DisplayName = "Unsortable", Description = "Unsortable view", DefaultSortField = nameof(InvalidSortContext.Name))]
    [Pageable(DefaultSize = 5, MaxSize = 10)]
    private sealed class NotSortableView;

    [QuerySource(DisplayName = "Members", Description = "Test members", Source = "Test data")]
    [global::Kaleido.Registry.KaleidoAuthorization(Policy = "source-policy", Roles = "reader")]
    private sealed class TestSource;

    [QuerySource(DisplayName = "Other", Description = "Other test members")]
    private sealed class OtherSource;

    [QueryView(DisplayName = "Recent", Description = "Recent members", DefaultSortField = nameof(TestContext.Name))]
    [Pageable(DefaultSize = 5, MaxSize = 50)]
    [global::Kaleido.Registry.KaleidoAuthorization(Policy = "view-policy", Roles = "clinician")]
    private sealed class TestView;

    [QueryView(DisplayName = "Second", Description = "Second view")]
    private sealed class SecondView;

    [QueryView(DisplayName = "Other", Description = "Other view")]
    private sealed class OtherView;

    [QueryView(DisplayName = "Inherited", Description = "Inherited access")]
    private sealed class InheritingView;

    private sealed record TestContext
    {
        [Filterable(FilterOperator.Equals, FilterOperator.NotEquals)]
        [Searchable(Priority = 1, MatchMode = MatchMode.StartsWith)]
        [Sortable]
        public string Name { get; init; } = string.Empty;
    }

    private sealed record TestParameters
    {
        public string Term { get; init; } = string.Empty;
    }

    private sealed record TestResult
    {
        public string Id { get; init; } = string.Empty;
    }
}

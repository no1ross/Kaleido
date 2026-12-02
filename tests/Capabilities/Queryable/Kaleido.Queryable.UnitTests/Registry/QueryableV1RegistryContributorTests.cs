using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Queryable.Registry.UnitTests;

public sealed class QueryableV1RegistryContributorTests : Kaleido.UnitTests.SutFixture
{
    private static QueryableV1RegistryContributor CreateSut(
        IQuerySourceRegistry sources,
        IQueryViewRegistry views,
        global::Kaleido.Registry.IRegistryV1ValueProjector projector) =>
        new(sources, views, new KaleidoServiceOptions { ServiceName = "member", ServiceVersion = "1" }, projector);

    [Fact]
    public void Queryables_UseV1DefinitionsForSourceAndIndependentView()
    {
        var source = Source(typeof(TestSource), "members", new global::Kaleido.Registry.AuthorizationMetadata("source-policy", ["reader"])) with
        {
            Metadata = SourceMetadata("members", new global::Kaleido.Registry.AuthorizationMetadata("source-policy", ["reader"])) with
            {
                Fields = [new FieldMetadata
                {
                    Name = nameof(TestContext.Name), FieldType = typeof(string), DataType = new DataTypeDescriptor("string"),
                    IsFilterable = true, FilterOperators = [FilterOperator.Equals, FilterOperator.NotEquals],
                    IsSearchable = true, SearchPriority = 1, MatchMode = MatchMode.StartsWith, IsSortable = true,
                }],
                Parameters = [new QueryParameterMetadata
                {
                    Name = nameof(TestParameters.Term), Type = typeof(string), DataType = new DataTypeDescriptor("string"),
                }],
            },
        };
        var view = View(typeof(TestSource), "recent", new global::Kaleido.Registry.AuthorizationMetadata("view-policy", ["clinician"])) with
        {
            Metadata = ViewMetadata("recent", new global::Kaleido.Registry.AuthorizationMetadata("view-policy", ["clinician"])) with
            {
                Parameters = [new QueryParameterMetadata
                {
                    Name = nameof(TestParameters.Term), Type = typeof(string), DataType = new DataTypeDescriptor("string"),
                }],
                Pageable = new PageableMetadata(5, 50, nameof(TestContext.Name)),
            },
        };
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns([source]);
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns([view]);
        var projector = Projector();

        var catalog = CreateSut(sources.Object, views.Object, projector.Object);
        var query = Assert.Single(catalog.Queryables());

        Assert.Equal("members", query.Id);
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
        Assert.Equal("recent", publishedView.Id);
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
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns([
            Source(typeof(OtherSource), "zebra"), Source(typeof(TestSource), "alpha")
        ]);
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns([
            View(typeof(OtherSource), "other", viewType: typeof(OtherView)),
            View(typeof(TestSource), "second", viewType: typeof(SecondView)),
            View(typeof(TestSource), "first")
        ]);
        var projector = Projector();

        var sut = CreateSut(sources.Object, views.Object, projector.Object);
        var published = sut.Queryables();

        Assert.Same(published, sut.Queryables());
        Assert.Equal(["alpha", "zebra"], published.Select(x => x.Id));
        Assert.Equal(["first", "second"], published[0].Views.Select(x => x.Id));
        Assert.Equal("other", Assert.Single(published[1].Views).Id);
        sources.VerifyGet(x => x.Registrations, Times.Once);
    }

    [Fact]
    public void ExecutionBinding_ResolvesTheSameV1DefinitionAndCanonicalClrMember()
    {
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns([Source(typeof(TestSource), "members") with
        {
            Metadata = SourceMetadata("members", global::Kaleido.Registry.AuthorizationMetadata.Unspecified) with
            {
                Fields = [new FieldMetadata
                {
                    Name = nameof(TestContext.Name), FieldType = typeof(string), DataType = new DataTypeDescriptor("string"),
                }],
            },
        }]);
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns([]);

        var catalog = CreateSut(sources.Object, views.Object, Projector().Object);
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
        var source = Source(typeof(TestSource), "members") with
        {
            ParametersType = typeof(NestedParameters),
            Metadata = SourceMetadata("members", global::Kaleido.Registry.AuthorizationMetadata.Unspecified) with
            {
                Parameters =
                [
                    new QueryParameterMetadata { Name = nameof(NestedParameters.Items), Type = typeof(IEnumerable<NestedValue>), DataType = new DataTypeDescriptor("array") },
                    new QueryParameterMetadata { Name = nameof(NestedParameters.ByCode), Type = typeof(IReadOnlyDictionary<string, NestedValue>), DataType = new DataTypeDescriptor("object") },
                ],
            },
        };
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns([source]);
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns([]);

        var catalog = CreateSut(sources.Object, views.Object, projector.Object);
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
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns([
            Source(typeof(TestSource), "members", new global::Kaleido.Registry.AuthorizationMetadata("source-policy", ["reader"]))
        ]);
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns([View(typeof(TestSource), "summary")]);

        var source = Assert.Single(CreateSut(sources.Object, views.Object, Projector().Object).Queryables());

        var viewAccess = Assert.IsType<AccessDefinition>(Assert.Single(source.Views).Access);
        Assert.Equal(source.Access?.Mode, viewAccess.Mode);
        Assert.Equal("source-policy", Assert.Single(viewAccess.Requirements, x => x.Type == "policy-reference").Values.Single());
    }

    [Fact]
    public void Queryables_RejectMissingSourceRegistration()
    {
        var sources = new Mock<IQuerySourceRegistry>();
        sources.SetupGet(x => x.Registrations).Returns([]);
        var views = new Mock<IQueryViewRegistry>();
        views.SetupGet(x => x.Registrations).Returns([View(typeof(TestSource), "orphan")]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut(sources.Object, views.Object, Projector().Object));
    }

    private static QuerySourceRegistration Source(Type type, string name, global::Kaleido.Registry.AuthorizationMetadata? authorization = null) =>
        new(type, typeof(TestContext), typeof(TestResult), typeof(TestParameters), SourceMetadata(name, authorization ?? global::Kaleido.Registry.AuthorizationMetadata.Unspecified));

    private static QuerySourceMetadata SourceMetadata(string name, global::Kaleido.Registry.AuthorizationMetadata authorization) =>
        new(name, "desc", "display", null, QuerySourceKind.Local, null, [], [], [], authorization);

    private static QueryViewRegistration View(
        Type source,
        string name,
        global::Kaleido.Registry.AuthorizationMetadata? authorization = null,
        Type? viewType = null) =>
        new(viewType ?? typeof(TestView), typeof(TestResult), typeof(TestParameters), source, typeof(TestContext), ViewMetadata(name, authorization));

    private static QueryViewMetadata ViewMetadata(string name, global::Kaleido.Registry.AuthorizationMetadata? authorization) =>
        new(name, "display", "desc", null, null, null, authorization);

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

    private sealed record NestedValue
    {
        public string Code { get; init; } = string.Empty;
    }

    private sealed record NestedParameters
    {
        public IEnumerable<NestedValue> Items { get; init; } = [];
        public IReadOnlyDictionary<string, NestedValue> ByCode { get; init; } = new Dictionary<string, NestedValue>();
    }

    private sealed class TestSource;

    private sealed class OtherSource;

    private sealed class TestView;

    private sealed class SecondView;

    private sealed class OtherView;

    private sealed record TestContext
    {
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

using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Http.UnitTests;

public sealed class QueryableHttpRegistryBindingContributorTests : Kaleido.UnitTests.SutFixture
{
    private static QueryableHttpRegistryBindingContributor CreateSut() => new();

    [Fact]
    public void Bind_AddsOnlyHttpQueryOperationsToThePublishedSourceAndViews()
    {
        var field = new ValueDefinition
        {
            Id = "name",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        };
        var view = new QueryableViewDefinition
        {
            Id = "RecentView",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
        };
        var source = new QueryableDefinition
        {
            Id = "CatalogSource",
            Description = "Catalog entries",
            Fields = [field],
            Views = [view],
        };

        var result = CreateSut().Bind(source);

        Assert.Equal("Catalog entries", result.Description);
        var sourceBinding = Assert.Single(result.Bindings);
        Assert.Equal(("http", "query", "POST", "/queryable/catalogsource/query"),
            (sourceBinding.Transport, sourceBinding.Operation, sourceBinding.Http?.Method, sourceBinding.Http?.Path));
        var viewBinding = Assert.Single(Assert.Single(result.Views).Bindings);
        Assert.Equal("/queryable/catalogsource/recentview/query", viewBinding.Http?.Path);
        Assert.Same(field, Assert.Single(result.Fields));
        Assert.Empty(source.Bindings);
        Assert.Empty(view.Bindings);
    }

    [Fact]
    public void Bind_PreservesExistingNonHttpOperationsAndViewPaging()
    {
        var other = new BindingDefinition { Transport = "grpc", Operation = "query" };
        var paging = new PagingDefinition { DefaultPageSize = 10, MaximumPageSize = 100 };
        var view = new QueryableViewDefinition
        {
            Id = "RecentView",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
            Paging = paging,
            Bindings = [other],
        };
        var source = new QueryableDefinition { Id = "CatalogSource", Views = [view], Bindings = [other] };

        var result = CreateSut().Bind(source);

        Assert.Same(other, result.Bindings[0]);
        Assert.Same(other, Assert.Single(result.Views).Bindings[0]);
        Assert.Same(paging, Assert.Single(result.Views).Paging);
    }
}

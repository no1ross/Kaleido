using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Grpc.UnitTests;

public sealed class QueryableGrpcRegistryBindingContributorTests : SutFixture
{
    private static QueryableGrpcRegistryBindingContributor CreateSut() => new();

    [Fact]
    public void Bind_AddsTheSameGrpcMethodToSourceAndViewsWithoutChangingRules()
    {
        var original = new BindingDefinition
        {
            Transport = "http",
            Operation = "query",
            Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/catalogsource/query" },
        };
        var paging = new PagingDefinition { DefaultPageSize = 10, MaximumPageSize = 100 };
        var view = new QueryableViewDefinition
        {
            Id = "RecentView",
            Paging = paging,
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
            Bindings = [original],
        };
        var source = new QueryableDefinition { Id = "CatalogSource", Views = [view], Bindings = [original] };

        var published = CreateSut().Bind(source);

        Assert.Same(original, published.Bindings[0]);
        var query = Assert.Single(published.Bindings, binding => binding.Transport == "grpc");
        Assert.Equal(("query", "kaleido.queryable.v1.KaleidoQueryable", "Query"),
            (query.Operation, query.Grpc?.Service, query.Grpc?.Method));
        var result = Assert.Single(published.Views);
        Assert.Equal(paging, result.Paging);
        var bound = Assert.Single(result.Bindings, binding => binding.Transport == "grpc");
        Assert.Equal((query.Operation, query.Grpc), (bound.Operation, bound.Grpc));
        Assert.Same(original, result.Bindings[0]);
        Assert.Single(source.Bindings);
        Assert.Single(view.Bindings);
    }
}

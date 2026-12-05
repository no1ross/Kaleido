using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Http.Client.UnitTests;

public sealed class QueryablePublishedHttpRouteTests : Kaleido.UnitTests.SutFixture
{
    private static readonly TransportRouteDefinition Route = new() { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/" } };
    [Fact]
    public void RequirePath_UsesThePublishedLocalPath()
    {
        var path = "/queryable/my-context/query";

        Assert.Equal(path, Route.RequirePath(path, "my-context"));
    }

    [Theory]
    [InlineData("/member/2/queryable/my-context/query")]
    [InlineData("https://other.test/queryable/my-context/query")]
    [InlineData("//queryable/my-context/query")]
    [InlineData("/queryable/../secret")]
    [InlineData("/queryable/%2e%2e/secret")]
    [InlineData("/queryable/my-context/query?next=other")]
    [InlineData("/queryable/other/query")]
    [InlineData("/queryable/my-context/other/query")]
    [InlineData("/queryable/my-context/state")]
    public void RequirePath_RefusesUnsafeOrPrefixedPaths(string path)
    {
        var exception = Assert.Throws<KaleidoRegistryClientException>(() => Route.RequirePath(path, "my-context"));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }

    [Fact]
    public void RequirePath_UsesOnlyThePublishedViewPath()
    {
        Assert.Equal("/queryable/my-context/grid/query", Route.RequirePath("/queryable/my-context/grid/query", "my-context", "grid"));
        Assert.Throws<KaleidoRegistryClientException>(() => Route.RequirePath("/queryable/my-context/other/query", "my-context", "grid"));
    }

    [Fact]
    public void RequirePath_RefusesANullPath()
    {
        Assert.Throws<KaleidoRegistryClientException>(() => Route.RequirePath(null, "my-context"));
    }

    [Fact]
    public void RequirePath_RefusesAnUnsafeGatewayRoute()
    {
        var exception = Assert.Throws<KaleidoRegistryClientException>(() =>
            new TransportRouteDefinition { Transport = "http", Http = new HttpRouteDefinition { BasePath = "https://other.test/member/1" } }
                .RequirePath("/queryable/my-context/query", "my-context"));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }
}

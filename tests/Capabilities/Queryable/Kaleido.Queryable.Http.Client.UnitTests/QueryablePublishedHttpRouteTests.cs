namespace Kaleido.Queryable.Http.Client.UnitTests;

public sealed class QueryablePublishedHttpRouteTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void RequirePath_UsesThePublishedLocalPath()
    {
        var path = "/queryable/my-context/query";

        Assert.Equal(path, QueryablePublishedHttpRoute.RequirePath(path, "/"));
    }

    [Theory]
    [InlineData("/member/2/queryable/my-context/query")]
    [InlineData("https://other.test/queryable/my-context/query")]
    [InlineData("//queryable/my-context/query")]
    [InlineData("/queryable/../secret")]
    [InlineData("/queryable/%2e%2e/secret")]
    [InlineData("/queryable/my-context/query?next=other")]
    public void RequirePath_RefusesUnsafeOrPrefixedPaths(string path)
    {
        var exception = Assert.Throws<KaleidoRegistryClientException>(() => QueryablePublishedHttpRoute.RequirePath(path, "/"));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }

    [Fact]
    public void RequirePath_RefusesANullPath()
    {
        Assert.Throws<KaleidoRegistryClientException>(() => QueryablePublishedHttpRoute.RequirePath(null, "/"));
    }

    [Fact]
    public void RequirePath_RefusesAnUnsafeGatewayRoute()
    {
        var exception = Assert.Throws<KaleidoRegistryClientException>(() =>
            QueryablePublishedHttpRoute.RequirePath("/queryable/my-context/query", "https://other.test/member/1"));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }
}

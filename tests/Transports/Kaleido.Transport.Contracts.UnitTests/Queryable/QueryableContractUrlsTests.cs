namespace Kaleido.Transport.Contracts.Queryable.UnitTests;

public sealed class QueryableContractUrlsTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void QueryablePrefix_IsServiceLocal() =>
        Assert.Equal("/queryable", QueryableContractUrls.QueryablePrefix);

    [Fact]
    public void LocalRoutes_DoNotDependOnServiceIdentity()
    {
        Assert.Equal("/queryable/Member/query", QueryableContractUrls.QuerySourceQuery("Member"));
        Assert.Equal("/queryable/Member/Summary/query", QueryableContractUrls.QueryViewQuery("Member", "Summary"));
    }
}

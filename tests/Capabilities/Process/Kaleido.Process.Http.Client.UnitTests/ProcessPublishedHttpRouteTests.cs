namespace Kaleido.Process.Http.Client.UnitTests;

public sealed class ProcessPublishedHttpRouteTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void RequirePath_AcceptsOnlyARelativeLocalProcessRoute()
    {
        Assert.Equal("/processes/execute",
            ProcessPublishedHttpRoute.RequirePath("/processes/execute", "/"));
    }

    [Theory]
    [InlineData("/radiology/3/processes/execute")]
    [InlineData("/processes/../registry")]
    [InlineData("/processes/%2e%2e/registry")]
    [InlineData("//processes/execute")]
    [InlineData("https://other.example/processes/execute")]
    [InlineData("/processes/execute?key=x")]
    [InlineData("/processes/execute#fragment")]
    [InlineData("/processes//execute")]
    [InlineData("/processes\\execute")]
    public void RequirePath_RefusesUnsafeOrPrefixedRoutes(string path)
    {
        var exception = Assert.Throws<KaleidoRegistryClientException>(() => ProcessPublishedHttpRoute.RequirePath(path, "/"));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }

    [Fact]
    public void RequirePath_RefusesAPrefixedGatewayRoute()
    {
        Assert.Throws<KaleidoRegistryClientException>(() => ProcessPublishedHttpRoute.RequirePath("/processes/execute", "/radiology/2"));
    }

    [Fact]
    public void ProcessState_ExpandsOnlyThePublishedStateTemplate()
    {
        var processId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

        Assert.Equal($"/processes/{processId:D}",
            ProcessPublishedHttpRoute.ProcessState("/processes/{processId}", processId, "/"));
    }

    [Theory]
    [InlineData("/processes/{wrong}")]
    [InlineData("/processes/{processId}/{processId}")]
    [InlineData("/radiology/3/processes/{processId}")]
    public void ProcessState_RefusesUnpublishedOrAmbiguousPlaceholders(string template)
    {
        var exception = Assert.Throws<KaleidoRegistryClientException>(() =>
            ProcessPublishedHttpRoute.ProcessState(template, Guid.NewGuid(), "/"));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, exception.Code);
    }
}

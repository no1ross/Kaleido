using System.Net.Http.Headers;

namespace Kaleido.Registry.Http.Client.UnitTests;

public sealed class KaleidoLocalRegistryTargetResolverTests : SutFixture, IDisposable
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
    private readonly Mock<HttpMessageHandler> handler = new(MockBehavior.Strict);
    private readonly List<HttpRequestMessage> requests = [];
    private readonly HttpClient client;
    private Func<HttpRequestMessage, HttpResponseMessage> answer;

    public KaleidoLocalRegistryTargetResolverTests()
    {
        var catalog = Registry();
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(catalog, options: KaleidoJsonOptions.Options),
            Headers = { ETag = new EntityTagHeaderValue("\"r1\"") },
        };
        handler.Protected().Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requests.Add(request);
                return answer(request);
            });
        client = new HttpClient(handler.Object, disposeHandler: false) { BaseAddress = new Uri("https://gateway.test/") };
    }

    private static KaleidoRegistry Registry(string version = "2", string route = "/member/2", string serviceName = "member") => new()
    {
        Queryables = [new QueryableRegistryItem { Name = "Members", ServiceName = serviceName, ServiceVersion = version }],
        Routes = [new RegistryServiceRoute
        {
            ServiceName = serviceName,
            ServiceVersion = version,
            Transports = [new RegistryTransportRoute { Transport = "http", GatewayRoute = route }],
        }],
    };

    private KaleidoLocalRegistryTargetResolver CreateSut()
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(KaleidoHttpRegistryClient.ClientName)).Returns(client);
        var selector = new Mock<IKaleidoTransportSelector>();
        selector.Setup(x => x.Select(It.IsAny<IReadOnlyCollection<RegistryTransportRoute>>(), It.IsAny<IReadOnlyCollection<string>>()))
            .Returns((IReadOnlyCollection<RegistryTransportRoute> routes, IReadOnlyCollection<string> _) => Assert.Single(routes));
        var correlation = new Mock<IKaleidoCorrelationContextAccessor>();
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
        return new KaleidoLocalRegistryTargetResolver(factory.Object, selector.Object, correlation.Object,
            new KaleidoServiceOptions { ServiceName = "caller" }, time);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MissingVersion_RefusesWithoutCallingTheGateway()
    {
        using var resolver = CreateSut();

        await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", null, ["http"], Cancel));
        Assert.Empty(requests);
    }

    [Fact]
    public async Task VersionedRead_UsesTargetCatalogAndRevalidatesAfterTheCacheInterval()
    {
        using var resolver = CreateSut();

        var target = await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal("/member/2", target.Transport.GatewayRoute);
        Assert.Equal("/member/2/registry", Assert.Single(requests).RequestUri?.AbsolutePath);
        Assert.Equal("Members", Assert.Single(target.Registry.Queryables).Name);

        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Single(requests);
        time.Advance(TimeSpan.FromSeconds(30));
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal(2, requests.Count);
        Assert.Equal("\"r1\"", requests[^1].Headers.IfNoneMatch.Single().ToString());
    }

    [Fact]
    public async Task Cache_EvictsAnOldTargetAfterItsBoundedCapacity()
    {
        answer = request =>
        {
            var service = request.RequestUri?.AbsolutePath.Split('/')[1] ?? string.Empty;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(Registry(route: $"/{service}/2", serviceName: service), options: KaleidoJsonOptions.Options),
            };
        };
        using var resolver = CreateSut();

        for (var i = 0; i < 129; i++)
        {
            await resolver.ResolveAsync($"member{i}", "2", ["http"], Cancel);
        }

        Assert.Equal(129, requests.Count);
    }

    [Fact]
    public async Task FailedRefresh_DoesNotSilentlyUseTheLastLocalCatalog()
    {
        using var resolver = CreateSut();
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        time.Advance(TimeSpan.FromSeconds(30));
        answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task EmptySuccessfulLocalRead_RefusesAnInvalidCatalog()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create<KaleidoRegistry?>(null, options: KaleidoJsonOptions.Options),
        };
        using var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.EmptyResponse, failure.Code);
    }

    [Fact]
    public async Task NoContentLocalRead_ReportsEmptyResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        using var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.EmptyResponse, failure.Code);
    }

    [Fact]
    public async Task MissingCollections_ReportInvalidResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"processes":[],"queryables":[],"routes":null}""", System.Text.Encoding.UTF8, "application/json"),
        };
        using var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Fact]
    public async Task MalformedLocalDocument_ReportsInvalidResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{", System.Text.Encoding.UTF8, "application/json"),
        };
        using var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Fact]
    public async Task UnreachableTarget_ReportsRouteUnavailableWithoutCentralFallback()
    {
        answer = _ => throw new HttpRequestException("No route to the target");
        using var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Single(requests);
    }

    [Fact]
    public async Task DuplicatePublishedRoutes_ReportAnUnavailableTarget()
    {
        var catalog = Registry();
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(catalog with { Routes = [.. catalog.Routes, .. catalog.Routes] }, options: KaleidoJsonOptions.Options),
        };
        using var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
    }

    [Theory]
    [InlineData("3", "/member/3")]
    [InlineData("2", "/other/2")]
    public async Task RegistryForAnotherVersionOrRoute_IsRejected(string version, string route)
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(Registry(version, route), options: KaleidoJsonOptions.Options),
        };
        using var resolver = CreateSut();

        await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));
    }

    public void Dispose()
    {
        client.Dispose();
    }
}

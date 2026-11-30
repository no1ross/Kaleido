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
        client = new HttpClient(handler.Object, disposeHandler: false);
    }

    private static KaleidoRegistry Registry(string version = "2", string route = "/", string serviceName = "member") => new()
    {
        Queryables = [new QueryableRegistryItem { Name = "Members", ServiceName = serviceName, ServiceVersion = version }],
        Routes = [new RegistryServiceRoute
        {
            ServiceName = serviceName,
            ServiceVersion = version,
            Transports = [new RegistryTransportRoute { Transport = "http", GatewayRoute = route }],
        }],
    };

    private static KaleidoDirectTargetOptions Target(string service = "member", string version = "2") => new()
    {
        ServiceName = service,
        ServiceVersion = version,
        BaseUrl = $"https://{service}.test/",
    };

    private KaleidoLocalRegistryTargetResolver CreateSut(IReadOnlyCollection<KaleidoDirectTargetOptions>? configured = null,
        KaleidoLocalRegistryCacheState? shared = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(KaleidoHttpRegistryClient.ClientName)).Returns(client);
        var selector = new Mock<IKaleidoTransportSelector>();
        selector.Setup(x => x.Select(It.IsAny<IReadOnlyCollection<RegistryTransportRoute>>(), It.IsAny<IReadOnlyCollection<string>>()))
            .Returns((IReadOnlyCollection<RegistryTransportRoute> routes, IReadOnlyCollection<string> _) => Assert.Single(routes));
        var correlation = new Mock<IKaleidoCorrelationContextAccessor>();
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
        return new KaleidoLocalRegistryTargetResolver(factory.Object, selector.Object, correlation.Object,
            new KaleidoServiceOptions { ServiceName = "caller" }, new KaleidoClientOptions { Targets = configured ?? [Target()] },
            shared ?? new KaleidoLocalRegistryCacheState(), time);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SoleConfiguredVersion_ResolvesWithoutGuessingAnotherTarget()
    {
        var resolver = CreateSut();

        var target = await resolver.ResolveAsync("member", null, ["http"], Cancel);

        Assert.Equal("2", target.Service.ServiceVersion);
        Assert.Equal(new Uri("https://member.test/"), target.Origin);
        Assert.Equal("https://member.test/registry", Assert.Single(requests).RequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task AmbiguousVersion_RefusesBeforeReadingAnyRegistry()
    {
        var resolver = CreateSut([Target(), Target(version: "3")]);

        await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", null, ["http"], Cancel));
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData("member!", "2")]
    [InlineData("member", "-1")]
    public async Task InvalidTargetIdentity_RefusesBeforeSendingAnyRequest(string service, string version)
    {
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync(service, version, ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task UnconfiguredLookupTarget_RefusesBeforeSendingAnyRequest()
    {
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("orders", "1", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task VersionedRead_UsesTargetCatalogAndRevalidatesAfterTheCacheInterval()
    {
        var resolver = CreateSut();

        var target = await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal("/", target.Transport.GatewayRoute);
        Assert.Equal("https://member.test/registry", Assert.Single(requests).RequestUri?.AbsoluteUri);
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
    public async Task Cache_SharedAcrossResolverScopes_RevalidatesOnceForTheTarget()
    {
        var shared = new KaleidoLocalRegistryCacheState();
        var first = CreateSut(shared: shared);
        var second = CreateSut(shared: shared);

        await first.ResolveAsync("member", "2", ["http"], Cancel);
        await second.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Single(requests);

        time.Advance(TimeSpan.FromSeconds(30));
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        await second.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal(2, requests.Count);
        Assert.Equal("\"r1\"", requests[^1].Headers.IfNoneMatch.Single().ToString());
    }

    [Fact]
    public async Task Cache_EvictsAnOldTargetAfterItsBoundedCapacity()
    {
        answer = request =>
        {
            var service = request.RequestUri?.Host.Split('.')[0] ?? string.Empty;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(Registry(serviceName: service), options: KaleidoJsonOptions.Options),
            };
        };
        var resolver = CreateSut([.. Enumerable.Range(0, 129).Select(i => Target($"member{i}"))]);

        for (var i = 0; i < 129; i++)
        {
            await resolver.ResolveAsync($"member{i}", "2", ["http"], Cancel);
        }

        Assert.Equal(129, requests.Count);
    }

    [Fact]
    public async Task FailedRefresh_DoesNotSilentlyUseTheLastLocalCatalog()
    {
        var resolver = CreateSut();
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
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.EmptyResponse, failure.Code);
    }

    [Fact]
    public async Task NoContentLocalRead_ReportsEmptyResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        var resolver = CreateSut();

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
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Theory]
    [InlineData("""{"processes":[null],"queryables":[],"routes":[{"serviceName":"member","serviceVersion":"2","transports":[{"transport":"http","gatewayRoute":"/"}]}]}""")]
    [InlineData("""{"processes":[],"queryables":[null],"routes":[{"serviceName":"member","serviceVersion":"2","transports":[{"transport":"http","gatewayRoute":"/"}]}]}""")]
    [InlineData("""{"processes":[],"queryables":[],"routes":[{"serviceName":"member","serviceVersion":"2","transports":[null]}]}""")]
    [InlineData("""{"processes":[{"name":"Members","serviceName":"member","serviceVersion":"2","initialSteps":null}],"queryables":[],"routes":[]}""")]
    [InlineData("""{"processes":[{"name":"Members","serviceName":"member","serviceVersion":"2","initialSteps":[null]}],"queryables":[],"routes":[]}""")]
    [InlineData("""{"processes":[{"name":"Members","serviceName":"member","serviceVersion":"2","steps":[null]}],"queryables":[],"routes":[]}""")]
    [InlineData("""{"processes":[{"name":"Members","serviceName":"member","serviceVersion":"2","steps":[{"name":"Invalid","fields":null}]}],"queryables":[],"routes":[]}""")]
    [InlineData("""{"processes":[],"queryables":[{"name":"Members","serviceName":"member","serviceVersion":"2","views":[null]}],"routes":[]}""")]
    [InlineData("""{"processes":[],"queryables":[],"routes":[null]}""")]
    [InlineData("""{"processes":[],"queryables":[],"routes":[{"serviceName":"member","serviceVersion":"2","transports":null}]}""")]
    public async Task NullEntriesInTheLocalCatalog_ReportInvalidResponse(string document)
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(document, System.Text.Encoding.UTF8, "application/json"),
        };
        var resolver = CreateSut();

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
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Fact]
    public async Task UnreachableTarget_ReportsRouteUnavailableWithoutCentralFallback()
    {
        answer = _ => throw new HttpRequestException("No route to the target");
        var resolver = CreateSut();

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
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
    }

    [Theory]
    [InlineData("3", "/")]
    [InlineData("2", "/other")]
    public async Task RegistryForAnotherVersionOrRoute_IsRejected(string version, string route)
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(Registry(version, route), options: KaleidoJsonOptions.Options),
        };
        var resolver = CreateSut();

        await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));
    }

    public void Dispose()
    {
        client.Dispose();
    }
}

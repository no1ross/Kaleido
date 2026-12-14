using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Kaleido.Contracts.Registry.V1;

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
            Headers = { ETag = new EntityTagHeaderValue("\"r1\"", isWeak: true) },
        };
        handler.Protected().Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requests.Add(request);
                return answer(request);
            });
        client = new HttpClient(handler.Object, disposeHandler: false);
    }

    private static RegistryDocument Registry(string version = "2", string route = "/", string serviceName = "member")
    {
        var id = new ServiceReference { Name = serviceName, Version = version };
        return new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition
            {
                Id = id,
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Queryables = [new QueryableDefinition { Id = "Members", Views = [] }],
            }],
            Routing = [new RouteDefinition
            {
                Service = id,
                Transports = [new TransportRouteDefinition { Transport = "http", Http = new HttpRouteDefinition { BasePath = route } }],
            }],
        };
    }

    private static KaleidoDirectTargetOptions Target(string service = "member", string version = "2", string? transport = null) => new()
    {
        ServiceName = service,
        ServiceVersion = version,
        BaseUrl = $"https://{service}.test/",
        Transport = transport,
    };

    private KaleidoLocalRegistryTargetResolver CreateSut(IReadOnlyCollection<KaleidoDirectTargetOptions>? configured = null,
        KaleidoLocalRegistryCacheState? shared = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(KaleidoHttpRegistryClient.ClientName)).Returns(client);
        var selector = new Mock<IKaleidoTransportSelector>();
        selector.Setup(x => x.Select(It.IsAny<IReadOnlyCollection<TransportRouteDefinition>>(), It.IsAny<IReadOnlyCollection<string>>()))
            .Returns((IReadOnlyCollection<TransportRouteDefinition> routes, IReadOnlyCollection<string> supported) =>
                routes.SingleOrDefault(route => supported.Contains(route.Transport, StringComparer.OrdinalIgnoreCase)));
        var correlation = new Mock<IKaleidoCorrelationContextAccessor>();
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
        return new KaleidoLocalRegistryTargetResolver(factory.Object, selector.Object, correlation.Object,
            new KaleidoServiceOptions { ServiceName = "caller" }, new KaleidoClientOptions { Targets = configured ?? [Target()] },
            shared ?? new KaleidoLocalRegistryCacheState());
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SoleConfiguredVersion_ResolvesWithoutGuessingAnotherTarget()
    {
        var resolver = CreateSut();

        var target = await resolver.ResolveAsync("member", null, ["http"], Cancel);

        Assert.Equal("2", target.Service.Service.Version);
        Assert.Equal(RegistryAvailabilityNames.NotReported, target.Service.Availability.Status);
        Assert.Single(target.Service.Routing);
        Assert.Equal(RegistryContractNames.Version, target.Registry.Contract.Version);
        Assert.Equal(new Uri("https://member.test/"), target.Origin);
        Assert.Equal("https://member.test/registry", Assert.Single(requests).RequestUri?.AbsoluteUri);
        Assert.Equal(RegistryContractNames.Version, Assert.Single(Assert.Single(requests).Headers.GetValues("X-Kaleido-Registry-Contract-Version")));
    }

    [Fact]
    public async Task LocalCatalogWithoutASupportedTransport_DoesNotOfferAnUncallableTarget()
    {
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["grpc"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task GrpcTarget_RefusesHttpReadWithoutFallback()
    {
        var resolver = CreateSut([Target(transport: "grpc")]);

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task GrpcOnlyPublishedRoute_IsNotCachedByHttpResolver()
    {
        var catalog = Registry();
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(catalog with
            {
                Routing = [catalog.Routing[0] with { Transports = [new TransportRouteDefinition { Transport = "grpc" }] }],
            }, options: KaleidoJsonOptions.Options),
        };
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));
        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(catalog, options: KaleidoJsonOptions.Options) };
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal(2, requests.Count);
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
    public async Task VersionedRead_UsesVerifiedCatalogWithoutRefreshingAfterTimeAdvances()
    {
        var resolver = CreateSut();

        var target = await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal("/", target.Transport.Http?.BasePath);
        Assert.Equal("https://member.test/registry", Assert.Single(requests).RequestUri?.AbsoluteUri);
        Assert.Equal("Members", Assert.Single(Assert.Single(target.Registry.Services).Queryables).Id);

        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Single(requests);
        time.Advance(TimeSpan.FromDays(1));
        answer = _ => throw new HttpRequestException("Catalog must not be re-read");
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Single(requests);
    }

    [Fact]
    public async Task Cache_SharedAcrossResolverScopes_NeverReReadsVerifiedCatalog()
    {
        var shared = new KaleidoLocalRegistryCacheState();
        var first = CreateSut(shared: shared);
        var second = CreateSut(shared: shared);

        await first.ResolveAsync("member", "2", ["http"], Cancel);
        await second.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Single(requests);

        time.Advance(TimeSpan.FromDays(1));
        answer = _ => throw new HttpRequestException("Catalog must not be re-read");
        await second.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Single(requests);
    }

    [Fact]
    public async Task Cache_RetainsEveryConfiguredTargetWithoutEviction()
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

        answer = _ => throw new HttpRequestException("Catalog must not be re-read");
        await resolver.ResolveAsync("member0", "2", ["http"], Cancel);
        Assert.Equal(129, requests.Count);
    }

    [Fact]
    public async Task FailedFirstRead_DoesNotCacheAnUnverifiedCatalog()
    {
        var resolver = CreateSut();
        answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));
        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);

        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(Registry(), options: KaleidoJsonOptions.Options),
        };
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task EmptySuccessfulLocalRead_RefusesAnInvalidCatalog()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create<RegistryDocument?>(null, options: KaleidoJsonOptions.Options),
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
    public async Task SuccessfulReadWithNoBody_ReportsEmptyResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Empty) };

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.EmptyResponse, failure.Code);
        Assert.Single(requests);
    }

    [Fact]
    public async Task NotModifiedBeforeTheFirstCatalogRead_DoesNotCreateAnEmptyCacheEntry()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Single(requests);
    }

    [Fact]
    public async Task CatalogWithoutAnEtag_IsCachedWithoutAConditionalRequest()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(Registry(), options: KaleidoJsonOptions.Options),
        };
        var resolver = CreateSut();

        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        time.Advance(TimeSpan.FromDays(1));
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);

        Assert.Single(requests);
        Assert.Empty(requests[0].Headers.IfNoneMatch);
    }

    [Fact]
    public async Task MissingCollections_ReportInvalidResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"contract":{"name":"kaleido-registry","version":"1.0"},"snapshot":{},"services":null,"routing":[]}""", System.Text.Encoding.UTF8, "application/json"),
        };
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Theory]
    [InlineData("""{"services":[null]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[null]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"queryables":[null]}]}""")]
    [InlineData("""{"routing":[null]}""")]
    [InlineData("""{"routing":[{"service":{"name":"member","version":"2"},"transports":null}]}""")]
    [InlineData("""{"routing":[{"service":{"name":"member","version":"2"},"transports":[null]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[{"id":"Members","initialSteps":null}]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[{"id":"Members","initialSteps":[null]}]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[{"id":"Members","steps":[null]}]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[{"id":"Members","steps":[{"id":"Invalid","inputs":null}]}]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"queryables":[{"id":"Members","views":[null]}]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":null}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"queryables":null}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[{"id":"Members","steps":[{"id":"Invalid","inputs":[],"bindings":null}]}]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"queryables":[{"id":"Members","views":null}]}]}""")]
    [InlineData("""{"routing":[{"service":{"name":"member","version":"2"},"transports":[{"transport":""}]}]}""")]
    [InlineData("""{"routing":[{"service":{"name":"member","version":"2"},"transports":[{"transport":"http"}]}]}""")]
    [InlineData("""{"contract":null}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":null,"processes":[],"queryables":[]}]}""")]
    [InlineData("""{"services":[{"id":{"name":"member","version":"2"},"availability":{"status":"notReported"},"processes":[{"id":"Members","initialSteps":[],"steps":[],"bindings":null}]}]}""")]
    public async Task InvalidLocalCatalogEntries_ReportInvalidResponse(string document)
    {
        var payload = (JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Registry(), KaleidoJsonOptions.Options))
            ?? throw new InvalidOperationException()).AsObject();
        foreach (var property in (JsonNode.Parse(document) ?? throw new InvalidOperationException()).AsObject())
        {
            payload[property.Key] = property.Value?.DeepClone();
        }
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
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
    public async Task UnreachableTargetTimeout_ReportsRouteUnavailableWithoutCentralFallback()
    {
        answer = _ => throw new TaskCanceledException("Direct target timed out");

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        Assert.Single(requests);
    }

    [Fact]
    public async Task DuplicatePublishedRoutes_ReportAnUnavailableTarget()
    {
        var catalog = Registry();
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(catalog with { Routing = [.. catalog.Routing, .. catalog.Routing] }, options: KaleidoJsonOptions.Options),
        };
        var resolver = CreateSut();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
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

    [Theory]
    [InlineData("other-registry", "1.0")]
    [InlineData("kaleido-registry", "2.0")]
    public async Task ForeignOrUnknownContract_FailsBeforeCaching(string name, string version)
    {
        var catalog = Registry();
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(catalog with { Contract = new RegistryContractDescriptor { Name = name, Version = version } },
                options: KaleidoJsonOptions.Options),
        };
        var resolver = CreateSut();
        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));
        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);

        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(catalog, options: KaleidoJsonOptions.Options) };
        await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal(2, requests.Count);
    }

    [Theory]
    [InlineData("missingService")]
    [InlineData("extraService")]
    [InlineData("foreignService")]
    [InlineData("wrongVersionService")]
    [InlineData("missingRoute")]
    [InlineData("extraRoute")]
    [InlineData("foreignRoute")]
    [InlineData("wrongVersionRoute")]
    [InlineData("unsafePath")]
    [InlineData("absolutePath")]
    public async Task UnexpectedServiceOrRoute_FailsClosedWithoutCaching(string mutation)
    {
        var catalog = Registry();
        var other = new ServiceReference { Name = "foreign", Version = "2" };
        var wrongVersion = new ServiceReference { Name = "member", Version = "3" };
        var invalid = mutation switch
        {
            "missingService" => catalog with { Services = [] },
            "extraService" => catalog with { Services = [.. catalog.Services, .. catalog.Services] },
            "foreignService" => catalog with { Services = [catalog.Services[0] with { Id = other }] },
            "wrongVersionService" => catalog with { Services = [catalog.Services[0] with { Id = wrongVersion }] },
            "missingRoute" => catalog with { Routing = [] },
            "extraRoute" => catalog with { Routing = [.. catalog.Routing, .. catalog.Routing] },
            "foreignRoute" => catalog with { Routing = [catalog.Routing[0] with { Service = other }] },
            "wrongVersionRoute" => catalog with { Routing = [catalog.Routing[0] with { Service = wrongVersion }] },
            "unsafePath" => Registry(route: "//foreign.test/"),
            _ => Registry(route: "https://foreign.test/"),
        };
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(invalid, options: KaleidoJsonOptions.Options) };
        var resolver = CreateSut();
        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => resolver.ResolveAsync("member", "2", ["http"], Cancel));
        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(catalog, options: KaleidoJsonOptions.Options) };
        var target = await resolver.ResolveAsync("member", "2", ["http"], Cancel);
        Assert.Equal(new Uri("https://member.test/"), target.Origin);
        Assert.Equal(2, requests.Count);
    }

    public void Dispose()
    {
        client.Dispose();
    }
}

using Kaleido.Contracts.Registry.V1;
using Kaleido.Transport.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Registry.Router.UnitTests;

public sealed class RegistryRouterProxyConfigProviderTests : SutFixture
{
    private static RegistryRouterProxyConfigProvider CreateSut(Mock<IKaleidoRegistrySource> source,
        IConfiguration? configuration = null, KaleidoRegistryRouterOptions? options = null, TimeProvider? time = null,
        Kaleido.Transport.AspNet.KaleidoHttpServerOptions? httpOptions = null) =>
        new(source.Object, configuration ?? new ConfigurationBuilder().Build(), options ?? new KaleidoRegistryRouterOptions
        {
            Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://catalog.test/" }],
        }, httpOptions ?? new Kaleido.Transport.AspNet.KaleidoHttpServerOptions(), time ?? TimeProvider.System, Mock.Of<ILogger<RegistryRouterProxyConfigProvider>>());

    private static RegistryDocument Document(string status = RegistryAvailabilityNames.Available, string version = "1") => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow, Revision = "revision" },
        Diagnostics = new RegistryDiagnostics(),
        Services = [new ServiceDefinition
        {
            Id = new ServiceReference { Name = "catalog", Version = version },
            Availability = new AvailabilityDefinition { Status = status },
            Queryables = [new QueryableDefinition
            {
                Id = "items",
                Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/items/query" }],
            }],
        }],
    };

    [Fact]
    public void TryMap_AllowsOnlyOneAuthorityRouterMapping()
    {
        using var sut = CreateSut(new Mock<IKaleidoRegistrySource>());

        Assert.True(sut.TryMap());
        Assert.False(sut.TryMap());
    }

    [Theory]
    [InlineData(RegistryAvailabilityNames.Available)]
    [InlineData(RegistryAvailabilityNames.Unavailable)]
    public async Task RefreshAsync_RoutesOnlyApprovedExactVersionEvenWhenUnavailable(string status)
    {
        var source = new Mock<IKaleidoRegistrySource>();
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Document(status));
        using var sut = CreateSut(source);

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        var route = Assert.Single(sut.GetConfig().Routes);
        var cluster = Assert.Single(sut.GetConfig().Clusters);
        Assert.Equal("/queryable/items/query", route.Match.Path);
        Assert.Equal(["POST"], route.Match.Methods);
        var headers = route.Match.Headers;
        Assert.NotNull(headers);
        Assert.Contains(headers, header => header.Name == KaleidoTargetHeaders.ServiceName && header.Values?.Contains("catalog") == true);
        Assert.Contains(headers, header => header.Name == KaleidoTargetHeaders.ServiceVersion && header.Values?.Contains("1") == true);
        var destinations = cluster.Destinations;
        Assert.NotNull(destinations);
        Assert.Equal("https://catalog.test/", Assert.Single(destinations).Value.Address);
        Assert.False(sut.ApprovedRoute("not-a-published-route", "https://catalog.test/"));
    }

    [Fact]
    public async Task RefreshAsync_RejectsAServiceNameOutsideTheApprovalMap()
    {
        var source = new Mock<IKaleidoRegistrySource>();
        var document = Document();
        var service = Assert.Single(document.Services);
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document with
        {
            Services = [service with { Id = new ServiceReference { Name = "unapproved", Version = "1" } }],
        });
        using var sut = CreateSut(source);

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(sut.GetConfig().Routes);
    }

    [Fact]
    public async Task RefreshAsync_AllowsOnlyAnExplicitlyApprovedPlaintextOrigin()
    {
        var source = new Mock<IKaleidoRegistrySource>();
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Document());
        using var sut = CreateSut(source, options: new KaleidoRegistryRouterOptions
        {
            Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "http://catalog.test/" }],
        }, httpOptions: new() { Transport = KaleidoHttpTransport.SecuredByPlatform });

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        var destinations = Assert.Single(sut.GetConfig().Clusters).Destinations;
        Assert.NotNull(destinations);
        Assert.Equal("http://catalog.test/", Assert.Single(destinations).Value.Address);
    }

    [Theory]
    [InlineData("/registry/status")]
    [InlineData("/queryable/{**catchAll}")]
    [InlineData("/queryable/../secrets")]
    [InlineData("/queryable/%2e%2e/secrets")]
    [InlineData("/processes/{unclosed")]
    public async Task RefreshAsync_RejectsUnsafePublishedPaths(string path)
    {
        var source = new Mock<IKaleidoRegistrySource>();
        var document = Document();
        var service = Assert.Single(document.Services);
        var queryable = Assert.Single(service.Queryables);
        var binding = Assert.Single(queryable.Bindings);
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document with
        {
            Services = [service with { Queryables = [queryable with { Bindings = [binding with { Path = path }] }] }],
        });
        using var sut = CreateSut(source);

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(sut.GetConfig().Routes);
        Assert.Empty(sut.GetConfig().Clusters);
    }

    [Fact]
    public async Task RefreshAsync_RejectsAnUnpublishedHttpMethod()
    {
        var source = new Mock<IKaleidoRegistrySource>();
        var document = Document();
        var service = Assert.Single(document.Services);
        var queryable = Assert.Single(service.Queryables);
        var binding = Assert.Single(queryable.Bindings);
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document with
        {
            Services = [service with { Queryables = [queryable with { Bindings = [binding with { Method = "DELETE" }] }] }],
        });
        using var sut = CreateSut(source);

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(sut.GetConfig().Routes);
    }

    [Fact]
    public async Task RefreshAsync_ExcludesUnapprovedVersionsAndRemovesMissingRegistrations()
    {
        var source = new Mock<IKaleidoRegistrySource>();
        source.SetupSequence(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Document())
            .ReturnsAsync(Document(version: "2"));
        using var sut = CreateSut(source);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        var first = sut.GetConfig();

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Empty(sut.GetConfig().Routes);
        Assert.True(first.ChangeToken.HasChanged);
    }

    [Fact]
    public async Task TwoRouterNodes_ConvergeAfterViewTtlAndRefreshInterval()
    {
        var time = new RouterClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var initial = time.GetUtcNow();
        var firstRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Source(firstRead);
        var second = Source(secondRead);
        using var nodeA = CreateSut(first, time: time);
        using var nodeB = CreateSut(second, time: time);
        await nodeA.StartAsync(TestContext.Current.CancellationToken);
        await nodeB.StartAsync(TestContext.Current.CancellationToken);
        await time.TimersScheduled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await nodeA.RefreshAsync(TestContext.Current.CancellationToken);
        await nodeB.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Empty(nodeA.GetConfig().Routes);
        Assert.Empty(nodeB.GetConfig().Routes);

        time.Advance(TimeSpan.FromSeconds(1));
        await Task.WhenAll(firstRead.Task, secondRead.Task).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (nodeA.GetConfig().Routes.Count == 0 || nodeB.GetConfig().Routes.Count == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }

        Assert.Single(nodeA.GetConfig().Routes);
        Assert.Single(nodeB.GetConfig().Routes);
        await nodeA.StopAsync(TestContext.Current.CancellationToken);
        await nodeB.StopAsync(TestContext.Current.CancellationToken);

        Mock<IKaleidoRegistrySource> Source(TaskCompletionSource<bool> read)
        {
            var source = new Mock<IKaleidoRegistrySource>();
            source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            {
                if (time.GetUtcNow() < initial + TimeSpan.FromSeconds(1))
                {
                    return Document() with { Services = [] };
                }

                read.TrySetResult(true);
                return Document();
            });
            return source;
        }
    }

    [Fact]
    public async Task Reload_RemovesApprovalImmediatelyAndRequiresFreshReadBeforeUsingNewVip()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Registry:Router:Targets:0:ServiceName"] = "catalog",
            ["Kaleido:Registry:Router:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Registry:Router:Targets:0:BaseUrl"] = "https://catalog.test/",
        }).Build();
        var source = new Mock<IKaleidoRegistrySource>();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).Callback(() => started.TrySetResult(true)).ReturnsAsync(Document());
        var time = new FakeTimeProvider();
        using var sut = CreateSut(source, configuration, new KaleidoRegistryRouterOptions(), time);
        await sut.StartAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        var routeId = Assert.Single(sut.GetConfig().Routes).RouteId;
        Assert.True(sut.ApprovedRoute(routeId, "https://catalog.test/"));
        var health = (Kaleido.Registry.Server.IRegistryHealthExpectations)sut;
        Assert.True(health.IsValid);
        Assert.Equal(("catalog", "1"), Assert.Single(health.ApprovedServices));

        configuration["Kaleido:Registry:Router:Targets:0:BaseUrl"] = "https://replacement.test/";
        ((IConfigurationRoot)configuration).Reload();
        Assert.Empty(sut.GetConfig().Routes);
        Assert.False(sut.ApprovedRoute(routeId, "https://catalog.test/"));
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(sut.ApprovedRoute(routeId, "https://replacement.test/"));
        Assert.False(sut.ApprovedRoute(routeId, "https://catalog.test/"));
        var destinations = Assert.Single(sut.GetConfig().Clusters).Destinations;
        Assert.NotNull(destinations);
        Assert.Equal("https://replacement.test/", Assert.Single(destinations).Value.Address);

        configuration["Kaleido:Registry:Router:Targets:0:ServiceVersion"] = "2";
        ((IConfigurationRoot)configuration).Reload();
        Assert.Empty(sut.GetConfig().Routes);
        Assert.Equal(("catalog", "2"), Assert.Single(health.ApprovedServices));
        configuration["Kaleido:Registry:Router:Targets:0:ServiceVersion"] = "1";
        configuration["Kaleido:Registry:Router:Targets:0:ServiceName"] = "other";
        ((IConfigurationRoot)configuration).Reload();
        Assert.Empty(sut.GetConfig().Routes);
        configuration["Kaleido:Registry:Router:Targets:0:ServiceName"] = "catalog";
        ((IConfigurationRoot)configuration).Reload();
        Assert.Empty(sut.GetConfig().Routes);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(sut.ApprovedRoute(routeId, "https://replacement.test/"));

        configuration["Kaleido:Registry:Router:Targets:0:BaseUrl"] = "https://user:secret@replacement.test/";
        ((IConfigurationRoot)configuration).Reload();
        Assert.Empty(sut.GetConfig().Routes);
        Assert.Empty(health.ApprovedServices);
        Assert.False(health.IsValid);
        Assert.False(sut.ApprovedRoute(routeId, "https://replacement.test/"));
        await sut.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RefreshAsync_PropagatesTheCallersCancellation()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var source = new Mock<IKaleidoRegistrySource>();
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(canceled.Token));
        using var sut = CreateSut(source);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.RefreshAsync(canceled.Token));
    }

    [Fact]
    public async Task RefreshAsync_PartialAuthorityReadRetainsOnlyTheLastGoodRoute()
    {
        var source = new Mock<IKaleidoRegistrySource>();
        source.SetupSequence(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Document())
            .ReturnsAsync(Document() with
            {
                Services = [],
                Diagnostics = new RegistryDiagnostics
                {
                    Errors = [new RegistryError { Code = "store_unavailable", Source = "registry" }],
                },
            });
        using var sut = CreateSut(source);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        var initial = sut.GetConfig();

        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Same(initial, sut.GetConfig());
    }

    [Fact]
    public async Task RefreshAsync_IgnoresHeartbeatOnlyStatusChangesAndRetainsRoutesOnStoreFailure()
    {
        var source = new Mock<IKaleidoRegistrySource>();
        source.SetupSequence(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Document())
            .ReturnsAsync(Document(RegistryAvailabilityNames.Unavailable))
            .ThrowsAsync(new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration, "Store read failed."));
        using var sut = CreateSut(source);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        var first = sut.GetConfig();

        await sut.RefreshAsync(TestContext.Current.CancellationToken);
        await sut.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Same(first, sut.GetConfig());
    }

    private sealed class RouterClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource<bool> scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int timers;

        public Task TimersScheduled => scheduled.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(1) && period == Timeout.InfiniteTimeSpan
                && Interlocked.Increment(ref timers) == 2)
            {
                scheduled.TrySetResult(true);
            }

            return timer;
        }
    }
}

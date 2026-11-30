namespace Kaleido.Registry.Http.Server.UnitTests;

public sealed class KaleidoLocalRegistrySourceTests : SutFixture
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private KaleidoRegistry catalog = new();

    private KaleidoLocalRegistrySource CreateSut() =>
        new(catalog, new KaleidoServiceOptions { ServiceName = "member", ServiceVersion = "2" }, time);

    [Fact]
    public async Task LocalSnapshot_ContainsOnlyThisVersionAndItsPublishedHttpRoute()
    {
        catalog = new KaleidoRegistry
        {
            Queryables = [new QueryableRegistryItem
            {
                Name = "Members",
                ServiceName = "member",
                ServiceVersion = "2",
                Bindings = new RegistryTransportBindings
                {
                    Http = [new RegistryHttpOperation { Operation = "query", Method = "POST", Path = "/queryable/members/query" }],
                },
            }],
        };

        var source = CreateSut();
        var snapshot = await source.GetAsync(TestContext.Current.CancellationToken);
        var availability = await source.GetAvailabilityAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Members", Assert.Single(snapshot.Queryables).Name);
        Assert.Equal("/queryable/members/query", Assert.Single(Assert.Single(snapshot.Queryables).Bindings.Http).Path);
        Assert.Empty(snapshot.Processes);
        Assert.Equal("/", Assert.Single(Assert.Single(snapshot.Routes).Transports).GatewayRoute);
        Assert.Equal("2", Assert.Single(availability.Services).ServiceVersion);
        Assert.Equal(snapshot.Revision, availability.CapabilitiesRevision);
    }

    [Fact]
    public async Task EmptyLocalCatalog_DoesNotInventCallBindings()
    {
        var snapshot = await CreateSut().GetAsync(TestContext.Current.CancellationToken);

        var route = Assert.Single(snapshot.Routes);
        Assert.Equal(("member", "2"), (route.ServiceName, route.ServiceVersion));
        Assert.Empty(route.Transports);
        Assert.Empty(snapshot.Queryables);
        Assert.Empty(snapshot.Processes);
        Assert.NotNull(snapshot.Revision);
        Assert.False(snapshot.IsPartial);
    }
}

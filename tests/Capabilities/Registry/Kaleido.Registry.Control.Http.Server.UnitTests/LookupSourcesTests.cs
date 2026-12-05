using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Control.Http.Server.UnitTests;

public sealed class LookupSourcesTests : Kaleido.UnitTests.SutFixture
{
    private static readonly ServiceDefinition Member = Service("member", "1", "MemberSource");
    private static readonly ServiceDefinition Chart = Service("clinic", "1", "ChartSource");

    private static ServiceDefinition Service(string name, string version, string queryable) => new()
    {
        Id = new ServiceReference { Name = name, Version = version },
        Availability = new AvailabilityDefinition { Status = "available" },
        Queryables = [new QueryableDefinition { Id = queryable }],
    };

    private static LookupSources CreateSut(IReadOnlyList<ServiceDefinition>? known = null) => new(known ?? [Member, Chart]);

    private static LookupSourceDefinition Lookup(string service, string source, string version = "1") => new()
    {
        Service = new ServiceReference { Name = service, Version = version },
        Queryable = source,
        ValueField = "Id",
        Group = source,
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("MEMBER", "membersource", "member")]
    [InlineData("clinic", "ChartSource", "clinic")]
    public async Task FindAsync_ResolvesTheSourceInTheCentralRegistry(string service, string name, string expected) =>
        Assert.Equal(expected, (await CreateSut().FindAsync(Lookup(service, name), Cancel))?.Service.Name);

    [Fact]
    public async Task FindAsync_TwoVersionsOfOneService_OnlyMatchesThePinnedVersion()
    {
        var sut = CreateSut([Member with { Id = Member.Id with { Version = "2" } }, Member]);
        Assert.Equal("1", (await sut.FindAsync(Lookup("MEMBER", "membersource"), Cancel))?.Service.Version);
        Assert.Equal("2", (await sut.FindAsync(Lookup("MEMBER", "membersource", "2"), Cancel))?.Service.Version);
        Assert.Null(await sut.FindAsync(Lookup("MEMBER", "membersource", "3"), Cancel));
    }

    [Fact]
    public async Task FindAsync_AnUnknownSource_IsNotFound() =>
        Assert.Null(await CreateSut().FindAsync(Lookup("nowhere", "GhostSource"), Cancel));

    [Fact]
    public async Task FindAsync_WithoutALookup_Throws() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateSut().FindAsync(null!, Cancel));

    [Fact]
    public async Task FindAsync_WhenCanceled_Stops()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().FindAsync(Lookup("member", "MemberSource"), canceled.Token));
    }
}

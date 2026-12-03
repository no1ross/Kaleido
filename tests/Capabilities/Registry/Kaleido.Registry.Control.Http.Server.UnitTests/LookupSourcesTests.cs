namespace Kaleido.Registry.Control.Http.Server.UnitTests;

public sealed class LookupSourcesTests : Kaleido.UnitTests.SutFixture
{
    private static readonly QueryableRegistryItem Member = new() { ServiceName = "member", ServiceVersion = "1", Name = "MemberSource" };
    private static readonly QueryableRegistryItem Chart = new() { ServiceName = "clinic", ServiceVersion = "1", Name = "ChartSource" };

    private static LookupSources CreateSut(IReadOnlyCollection<QueryableRegistryItem>? known = null) => new(known ?? [Member, Chart]);

    private static ProcessFieldLookup Lookup(string service, string source) =>
        new() { ServiceName = service, ServiceVersion = "1", Source = source, Field = "Id", Group = source };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("MEMBER", "membersource", "member")]
    [InlineData("clinic", "ChartSource", "clinic")]
    public async Task FindAsync_ResolvesTheSourceInTheCentralRegistry(string service, string name, string expected)
    {
        Assert.Equal(expected, (await CreateSut().FindAsync(Lookup(service, name), Cancel))?.ServiceName);
    }

    [Fact]
    public async Task FindAsync_TwoVersionsOfOneService_OnlyMatchesThePinnedVersion()
    {
        var sut = CreateSut([Member with { ServiceVersion = "2" }, Member]);
        var lookup = Lookup("MEMBER", "membersource");

        Assert.Equal("1", (await sut.FindAsync(lookup, Cancel))?.ServiceVersion);
        Assert.Equal("2", (await sut.FindAsync(lookup with { ServiceVersion = "2" }, Cancel))?.ServiceVersion);
        Assert.Null(await sut.FindAsync(lookup with { ServiceVersion = "3" }, Cancel));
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

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoKaleidoRegistryStoreTests : Kaleido.UnitTests.SutFixture
{
    private static MongoKaleidoRegistryStore CreateSut() =>
        new(new MongoRegistryDatabase(new MongoKaleidoDatabase("mongodb://localhost:27017", "registry_validation_tests")),
            Mock.Of<IMongoRegistryIndexes>(), new KaleidoRegistryOptions(), TimeProvider.System);

    [Fact]
    public async Task AddRegistrationAsync_WithNullRegistration_ThrowsBeforeWriting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.AddRegistrationAsync(null!, null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddRegistrationAsync_WithNullCapabilities_ThrowsBeforeWriting()
    {
        var sut = CreateSut();
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "orders",
            ServiceVersion = "1",
            BuildVersion = "build-1",
            RegisteredUtc = DateTimeOffset.UnixEpoch,
        };

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.AddRegistrationAsync(registration, null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveInstanceAsync_WithNullInstance_ThrowsBeforeWriting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.SaveInstanceAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetCapabilitiesAsync_WithNullBuildVersions_ThrowsBeforeQuerying()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.GetCapabilitiesAsync("orders", "1", null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetCapabilitiesAsync_WithNoBuildVersions_ReturnsEmptyWithoutQuerying()
    {
        var sut = CreateSut();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var capabilities = await sut.GetCapabilitiesAsync("orders", "1", [], cancellation.Token);

        Assert.Empty(capabilities);
    }
}

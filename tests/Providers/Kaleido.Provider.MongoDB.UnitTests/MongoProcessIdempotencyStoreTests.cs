namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoProcessIdempotencyStoreTests : Kaleido.UnitTests.SutFixture
{
    private static MongoProcessIdempotencyStore CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "idempotency_validation_tests"),
            Mock.Of<IMongoIdempotencyIndexes>(), TimeProvider.System);

    private static IdempotencyRecord Record(IdempotencyState state, IdempotencyReplay? replay = null) => new()
    {
        Key = "orders:request-1",
        AdmissionId = Guid.NewGuid(),
        RequestHash = "hash",
        State = state,
        Replay = replay,
        LeaseUntilUtc = DateTimeOffset.UnixEpoch.AddMinutes(1),
        ExpiresUtc = DateTimeOffset.UnixEpoch.AddHours(1),
    };

    [Fact]
    public async Task AdmitAsync_WithNullAdmission_ThrowsBeforeCreatingIndex()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.AdmitAsync(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(IdempotencyState.Completed)]
    [InlineData(IdempotencyState.OutcomeUnknown)]
    public async Task AdmitAsync_WhenAdmissionIsNotInProgress_ThrowsBeforeCreatingIndex(IdempotencyState state)
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.AdmitAsync(Record(state), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AdmitAsync_WithReplayOnInProgressAdmission_ThrowsBeforeCreatingIndex()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.AdmitAsync(Record(IdempotencyState.InProgress, new IdempotencyReplay("binary", [1])),
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CompleteAsync_WithNullResult_ThrowsBeforeUpdating()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.CompleteAsync(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(IdempotencyState.InProgress, false)]
    [InlineData(IdempotencyState.Completed, false)]
    [InlineData(IdempotencyState.OutcomeUnknown, true)]
    public async Task CompleteAsync_WithInvalidStateAndReplayCombination_ThrowsBeforeUpdating(
        IdempotencyState state, bool withReplay)
    {
        var sut = CreateSut();
        var replay = withReplay ? new IdempotencyReplay("binary", [1]) : null;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.CompleteAsync(Record(state, replay), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReleaseAsync_WithNullKey_ThrowsBeforeDeleting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.ReleaseAsync(null!, Guid.NewGuid(), TestContext.Current.CancellationToken));
    }
}

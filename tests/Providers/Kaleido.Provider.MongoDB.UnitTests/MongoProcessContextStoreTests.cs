namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoProcessContextStoreTests : Kaleido.UnitTests.SutFixture
{
    private static MongoProcessContextStore CreateSut() =>
        new(new MongoKaleidoDatabase("mongodb://localhost:27017", "context_validation_tests"), null!);

    [Fact]
    public async Task SaveAsync_WithNullContext_ThrowsBeforeWriting()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            sut.SaveAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveAsync_WithCanceledToken_DoesNotAttemptToWrite()
    {
        var sut = CreateSut();
        var context = new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "orders" };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.SaveAsync(context, cancellation.Token));
    }
}

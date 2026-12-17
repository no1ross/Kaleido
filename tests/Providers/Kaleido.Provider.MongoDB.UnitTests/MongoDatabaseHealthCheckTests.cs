using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoDatabaseHealthCheckTests : Kaleido.UnitTests.SutFixture
{
    private static MongoDatabaseHealthCheck CreateSut(IMongoDatabase database) => new(database, ["ProcessContexts"]);

    [Fact]
    public async Task DriverFailure_ReturnsSanitizedUnhealthyResult()
    {
        var database = new Mock<IMongoDatabase>();
        database.Setup(x => x.GetCollection<BsonDocument>("ProcessContexts", It.IsAny<MongoCollectionSettings>()))
            .Throws(new MongoException("mongodb://user:secret@localhost"));

        var result = await CreateSut(database.Object).CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Null(result.Exception);
        Assert.DoesNotContain("secret", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallerCancellation_IsNotReportedAsStoreFailure()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var database = new Mock<IMongoDatabase>();
        database.Setup(x => x.GetCollection<BsonDocument>("ProcessContexts", It.IsAny<MongoCollectionSettings>()))
            .Throws(new OperationCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateSut(database.Object).CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }
}

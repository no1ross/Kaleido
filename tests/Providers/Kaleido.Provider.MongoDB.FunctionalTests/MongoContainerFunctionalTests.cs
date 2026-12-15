using MongoDB.Bson;
using MongoDB.Driver;
namespace Kaleido.Provider.MongoDB.FunctionalTests;

[Collection(MongoReplicaSetFixture.Collection)]
public sealed class MongoContainerFunctionalTests(MongoReplicaSetFixture fixture)
{
    [Fact]
    public async Task MongoDbContainer_SupportsReplicaSetTransactions()
    {
        var client = new MongoClient(fixture.ConnectionString);
        var collection = client.GetDatabase("kaleido_smoke").GetCollection<BsonDocument>("records");
        var id = Guid.NewGuid().ToString("N");
        using var session = await client.StartSessionAsync(cancellationToken: TestContext.Current.CancellationToken);
        session.StartTransaction();
        await collection.InsertOneAsync(session, new BsonDocument("_id", id), cancellationToken: TestContext.Current.CancellationToken);
        await session.CommitTransactionAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(await collection.Find(new BsonDocument("_id", id)).FirstOrDefaultAsync(TestContext.Current.CancellationToken));
    }
}

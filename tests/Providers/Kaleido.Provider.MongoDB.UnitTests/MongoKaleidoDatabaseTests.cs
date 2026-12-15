namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoKaleidoDatabaseTests : Kaleido.UnitTests.SutFixture
{
    private const string Uri = "mongodb://localhost:27017";

    private static MongoKaleidoDatabase CreateSut(string connectionString = Uri, string databaseName = "service") =>
        new(connectionString, databaseName);

    [Fact]
    public void Constructor_SelectsTheNamedDatabaseWithoutConnecting()
    {
        var database = CreateSut();

        Assert.Equal("service", database.DatabaseName);
        Assert.Equal("service", database.Database.DatabaseNamespace.DatabaseName);
        Assert.Same(database.Client, database.Database.Client);
    }

    [Theory]
    [InlineData(Uri, "service", true)]
    [InlineData(Uri, "other", false)]
    [InlineData("mongodb://other-host:27017", "service", false)]
    [InlineData("mongodb://LOCALHOST:27017", "service", false)]
    [InlineData(Uri, "Service", false)]
    public void Matches_RequiresTheExactConnectionAndDatabase(string connectionString, string databaseName, bool expected)
    {
        Assert.Equal(expected, CreateSut().Matches(connectionString, databaseName));
    }
}

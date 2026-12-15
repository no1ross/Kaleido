using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

internal sealed class MongoKaleidoDatabase
{
    private readonly string _connectionString;

    internal MongoKaleidoDatabase(string connectionString, string databaseName)
    {
        _connectionString = connectionString;
        DatabaseName = databaseName;
        Client = new MongoClient(connectionString);
        Database = Client.GetDatabase(databaseName);
    }

    internal string DatabaseName { get; }

    internal IMongoClient Client { get; }

    internal IMongoDatabase Database { get; }

    internal bool Matches(string connectionString, string databaseName) =>
        string.Equals(_connectionString, connectionString, StringComparison.Ordinal)
        && string.Equals(DatabaseName, databaseName, StringComparison.Ordinal);
}

internal sealed record MongoRegistryDatabase(MongoKaleidoDatabase Value);

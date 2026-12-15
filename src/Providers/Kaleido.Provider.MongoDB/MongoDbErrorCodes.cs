namespace Kaleido.Provider.MongoDB;

/// <summary>MongoDB provider configuration and stored-record error codes.</summary>
public static class MongoDbErrorCodes
{
    /// <summary>A configured MongoDB URI is missing or invalid.</summary>
    public const string InvalidConnectionString = "mongo_invalid_connection_string";

    /// <summary>A named MongoDB connection is absent from configuration.</summary>
    public const string MissingConnectionString = "mongo_missing_connection_string";

    /// <summary>A MongoDB database name is missing or invalid.</summary>
    public const string InvalidDatabaseName = "mongo_invalid_database_name";

    /// <summary>MongoDB stores on one service received different database settings.</summary>
    public const string ConnectionStringMismatch = "mongo_connection_string_mismatch";

    /// <summary>A persisted MongoDB record does not satisfy the current store contract.</summary>
    public const string InvalidStoredRecord = "mongo_invalid_stored_record";

    /// <summary>A scope attempted two overlapping MongoDB Process transitions.</summary>
    public const string TransactionAlreadyActive = "mongo_transaction_already_active";

    /// <summary>A late Registry instance needs to re-register a build whose capability payload expired.</summary>
    public const string RegistrationExpired = "mongo_registry_registration_expired";
}

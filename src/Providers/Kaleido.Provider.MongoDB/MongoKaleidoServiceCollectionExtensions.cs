using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Driver;

namespace Kaleido.Provider.MongoDB;

/// <summary>Explicitly selects MongoDB for durable Kaleido service and control Registry stores.</summary>
public static class MongoKaleidoServiceCollectionExtensions
{
    /// <summary>Registers the Process context, Eventing outbox, server idempotency and Process transactions in one database.</summary>
    /// <param name="builder">The Kaleido builder.</param>
    /// <param name="connectionName">The connection name under <c>ConnectionStrings</c>.</param>
    /// <param name="databaseName">The database shared by these service stores.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="KaleidoConfigurationException">The connection or database name is missing/invalid, or a different store was selected.</exception>
    public static IKaleidoBuilder AddMongoProviders(this IKaleidoBuilder builder, string connectionName, string databaseName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        var connectionString = builder.Configuration[$"ConnectionStrings:{connectionName}"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.MissingConnectionString,
                $"ConnectionStrings:{connectionName} must name the MongoDB service database.");
        }

        Validate(connectionString, databaseName);
        return builder.AddMongoContextProvider(connectionString, databaseName)
            .AddMongoOutboxProvider(connectionString, databaseName)
            .AddMongoIdempotencyProvider(connectionString, databaseName);
    }

    /// <summary>Selects MongoDB for Process state and its transaction shared with an outbox on this database.</summary>
    /// <param name="builder">The Kaleido builder.</param>
    /// <param name="connectionString">The MongoDB connection URI.</param>
    /// <param name="databaseName">The service database.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddMongoContextProvider(this IKaleidoBuilder builder, string connectionString, string databaseName)
    {
        AddServiceDatabase(builder, connectionString, databaseName);
        builder.Services.TryAddScoped<IMongoKaleidoTransaction>(services => services.GetRequiredService<MongoTransactionSession>());
        builder.Services.TryAddSingleton<IMongoProcessContextIndexes, MongoProcessContextIndexes>();
        builder.AddContextStore<MongoProcessContextStore>().AddTransactions<MongoProcessTransactions>();
        RegisterServiceHealthCheck(builder.Services);
        return builder;
    }

    /// <summary>Selects MongoDB for the Eventing outbox, joining the active Process session when one exists.</summary>
    /// <param name="builder">The Kaleido builder.</param>
    /// <param name="connectionString">The MongoDB connection URI.</param>
    /// <param name="databaseName">The service database.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddMongoOutboxProvider(this IKaleidoBuilder builder, string connectionString, string databaseName)
    {
        AddServiceDatabase(builder, connectionString, databaseName);
        builder.Services.TryAddSingleton<IMongoOutboxIndexes, MongoOutboxIndexes>();
        builder.AddOutboxStore<MongoKaleidoOutboxStore>();
        RegisterServiceHealthCheck(builder.Services);
        return builder;
    }

    /// <summary>Selects MongoDB for server-side Process idempotency and opaque replay records.</summary>
    /// <param name="builder">The Kaleido builder.</param>
    /// <param name="connectionString">The MongoDB connection URI.</param>
    /// <param name="databaseName">The service database.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddMongoIdempotencyProvider(this IKaleidoBuilder builder, string connectionString, string databaseName)
    {
        AddServiceDatabase(builder, connectionString, databaseName);
        builder.AddIdempotencyStore<MongoProcessIdempotencyStore>();
        RegisterServiceHealthCheck(builder.Services);
        return builder;
    }

    /// <summary>Selects the authoritative control Registry store on a separate MongoDB database.</summary>
    /// <param name="builder">The Kaleido builder of the dedicated Registry host.</param>
    /// <param name="connectionString">The MongoDB connection URI.</param>
    /// <param name="databaseName">The authority's database, distinct from the service database.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="KaleidoConfigurationException">The connection or database is invalid or conflicts with a service store.</exception>
    public static IKaleidoBuilder AddMongoRegistryProvider(this IKaleidoBuilder builder, string connectionString, string databaseName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        Validate(connectionString, databaseName);
        if (ServiceDatabase(builder.Services) is { } service
            && string.Equals(service.DatabaseName, databaseName, StringComparison.OrdinalIgnoreCase))
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidDatabaseName,
                "The MongoDB control Registry requires a database separate from this host's service stores.");
        }

        var registered = builder.Services.Select(x => x.ImplementationInstance).OfType<MongoRegistryDatabase>().FirstOrDefault();
        if (registered is not null)
        {
            if (!registered.Value.Matches(connectionString, databaseName))
            {
                throw new KaleidoConfigurationException(MongoDbErrorCodes.ConnectionStringMismatch,
                    "The MongoDB control Registry was registered with different database settings.");
            }
        }
        else
        {
            builder.Services.AddSingleton(new MongoRegistryDatabase(new MongoKaleidoDatabase(connectionString, databaseName)));
        }

        builder.Services.TryAddSingleton<IMongoRegistryIndexes, MongoRegistryIndexes>();
        builder.AddRegistryStore<MongoKaleidoRegistryStore>();
        RegisterRegistryHealthCheck(builder.Services);
        return builder;
    }

    private sealed class ServiceHealthMarker;

    private sealed class RegistryHealthMarker;

    private static void RegisterServiceHealthCheck(IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(ServiceHealthMarker)))
        {
            return;
        }

        services.AddSingleton<ServiceHealthMarker>();
        services.AddHealthChecks().Add(new HealthCheckRegistration(MongoDatabaseHealthCheck.ServiceName,
            provider =>
            {
                var collections = new List<string>();
                if (services.Any(x => x.ServiceType == typeof(IProcessContextStore) && x.ImplementationType == typeof(MongoProcessContextStore)))
                {
                    collections.Add("ProcessContexts");
                }

                if (services.Any(x => x.ServiceType == typeof(IKaleidoOutboxStore) && x.ImplementationType == typeof(MongoKaleidoOutboxStore)))
                {
                    collections.Add("OutboxEvents");
                    collections.Add("OutboxRelays");
                }

                if (services.Any(x => x.ServiceType == typeof(IProcessIdempotencyStore) && x.ImplementationType == typeof(MongoProcessIdempotencyStore)))
                {
                    collections.Add("ProcessIdempotency");
                }

                return new MongoDatabaseHealthCheck(provider.GetRequiredService<MongoKaleidoDatabase>().Database, collections);
            }, HealthStatus.Unhealthy, ["kaleido", "mongo", "ready"], TimeSpan.FromSeconds(2)));
    }

    private static void RegisterRegistryHealthCheck(IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(RegistryHealthMarker)))
        {
            return;
        }

        services.AddSingleton<RegistryHealthMarker>();
        services.AddHealthChecks().Add(new HealthCheckRegistration(MongoDatabaseHealthCheck.RegistryName,
            provider => new MongoDatabaseHealthCheck(provider.GetRequiredService<MongoRegistryDatabase>().Value.Database,
                ["RegistryRegistrations", "RegistryRetiredBuilds", "RegistryInstances", "RegistryCurrentVersions", "RegistryWatch"]),
            HealthStatus.Unhealthy, ["kaleido", "registry", "ready"], TimeSpan.FromSeconds(2)));
    }

    private static void AddServiceDatabase(IKaleidoBuilder builder, string connectionString, string databaseName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        Validate(connectionString, databaseName);
        if (builder.Services.Select(x => x.ImplementationInstance).OfType<MongoRegistryDatabase>()
            .Any(registry => string.Equals(registry.Value.DatabaseName, databaseName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidDatabaseName,
                "A MongoDB service store cannot share this host's control Registry database.");
        }

        if (ServiceDatabase(builder.Services) is { } registered)
        {
            if (!registered.Matches(connectionString, databaseName))
            {
                throw new KaleidoConfigurationException(MongoDbErrorCodes.ConnectionStringMismatch,
                    "The MongoDB service stores were registered with different database settings.");
            }

            return;
        }

        builder.Services.AddSingleton(new MongoKaleidoDatabase(connectionString, databaseName));
        builder.Services.TryAddSingleton<IMongoIdempotencyIndexes, MongoIdempotencyIndexes>();
        builder.Services.TryAddScoped<MongoTransactionSession>();
        builder.Services.TryAddScoped<IMongoSessionState>(services => services.GetRequiredService<MongoTransactionSession>());
    }

    private static MongoKaleidoDatabase? ServiceDatabase(IServiceCollection services) =>
        services.Select(x => x.ImplementationInstance).OfType<MongoKaleidoDatabase>().FirstOrDefault();

    private static void Validate(string connectionString, string databaseName)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidConnectionString,
                "The MongoDB connection URI must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(databaseName) || Encoding.UTF8.GetByteCount(databaseName) > 64
            || databaseName.IndexOfAny(['/', '\\', '.', ' ', '"', '$', '*', '<', '>', '|', ':', '?']) >= 0)
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidDatabaseName,
                "The MongoDB database name is missing, exceeds 64 UTF-8 bytes or contains a reserved character.");
        }

        if (!IsValidMongoUri(connectionString))
        {
            throw new KaleidoConfigurationException(MongoDbErrorCodes.InvalidConnectionString,
                "The MongoDB connection URI is invalid.");
        }
    }

    private static bool IsValidMongoUri(string connectionString)
    {
        try
        {
            _ = MongoClientSettings.FromConnectionString(connectionString);
            return true;
        }
        catch (MongoConfigurationException)
        {
            return false;
        }
    }
}

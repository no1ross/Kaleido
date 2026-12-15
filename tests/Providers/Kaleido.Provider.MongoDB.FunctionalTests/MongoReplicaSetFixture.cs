using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.MongoDb;

namespace Kaleido.Provider.MongoDB.FunctionalTests;

public sealed class MongoReplicaSetFixture : IAsyncLifetime
{
    public const string Collection = "mongo-replica-set";

    private readonly MongoDbContainer _container = new MongoDbBuilder(
            "mongo:8.0.38@sha256:9441accde1ef1963cd2c03f8b375d0e68fd0eec1ee087fb5735a4a688023e4f4")
        .WithReplicaSet("rs0")
        .WithLogger(NullLogger.Instance)
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public ServiceProvider BuildProvider(string databaseName, string serviceName = "orders", bool registry = false,
        TimeProvider? time = null, KaleidoRegistryOptions? registryOptions = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        if (time is not null)
        {
            services.AddSingleton(time);
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:mongo"] = ConnectionString,
        }).Build();
        var builder = services.AddKaleido(configuration, new()
        {
            ServiceName = serviceName,
            ServiceVersion = "1",
            Assemblies = [typeof(MongoReplicaSetFixture).Assembly],
            TypeFilter = _ => false,
        });
        if (registry)
        {
            services.AddSingleton(registryOptions ?? new KaleidoRegistryOptions());
            builder.AddMongoRegistryProvider(ConnectionString, databaseName);
        }
        else
        {
            builder.AddEventing().AddMongoProviders("mongo", databaseName);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public async ValueTask InitializeAsync() => await _container.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

[CollectionDefinition(MongoReplicaSetFixture.Collection)]
public sealed class MongoReplicaSetCollection : ICollectionFixture<MongoReplicaSetFixture>;

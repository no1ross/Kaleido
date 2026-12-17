using Kaleido.Exceptions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Kaleido.Provider.MongoDB.UnitTests;

public sealed class MongoKaleidoServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private static readonly string Uri = $"mongodb://user:{Guid.NewGuid():N}@localhost:27017";
    private const string OtherUri = "mongodb://localhost:27018";

    public static TheoryData<string> ServiceRegistrations() =>
    [
        nameof(MongoKaleidoServiceCollectionExtensions.AddMongoContextProvider),
        nameof(MongoKaleidoServiceCollectionExtensions.AddMongoOutboxProvider),
        nameof(MongoKaleidoServiceCollectionExtensions.AddMongoIdempotencyProvider),
    ];

    private static IKaleidoBuilder CreateBuilder(IServiceCollection services, string? namedConnection = null)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.SetupGet(x => x.Services).Returns(services);
        builder.SetupGet(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:service"] = namedConnection }).Build());
        return builder.Object;
    }

    private static IKaleidoBuilder Register(IKaleidoBuilder builder, string registration, string uri, string database) =>
        registration switch
        {
            nameof(MongoKaleidoServiceCollectionExtensions.AddMongoContextProvider) => builder.AddMongoContextProvider(uri, database),
            nameof(MongoKaleidoServiceCollectionExtensions.AddMongoOutboxProvider) => builder.AddMongoOutboxProvider(uri, database),
            _ => builder.AddMongoIdempotencyProvider(uri, database),
        };

    private static Type? Registered<T>(IServiceCollection services) =>
        services.LastOrDefault(x => x.ServiceType == typeof(T))?.ImplementationType;

    private static void AddProbeHostDependencies(IServiceCollection services)
    {
        services.AddOptions();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new KaleidoServiceOptions { ServiceName = "orders", ServiceVersion = "1" });
        services.AddSingleton(new KaleidoRegistryOptions());
    }

    [Fact]
    public void AddMongoProviders_RegistersAllServiceStoresOnOneDatabase()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, Uri);

        Assert.Same(builder, builder.AddMongoProviders("service", "orders"));
        Assert.Equal(typeof(MongoProcessContextStore), Registered<IProcessContextStore>(services));
        Assert.Equal(typeof(MongoProcessTransactions), Registered<IProcessTransactions>(services));
        Assert.Equal(typeof(MongoKaleidoOutboxStore), Registered<IKaleidoOutboxStore>(services));
        Assert.Equal(typeof(MongoProcessIdempotencyStore), Registered<IProcessIdempotencyStore>(services));
        Assert.Null(Registered<IKaleidoRegistryStore>(services));
        Assert.Single(services, x => x.ServiceType == typeof(MongoKaleidoDatabase));
        Assert.Single(services, x => x.ServiceType == typeof(MongoTransactionSession));
    }

    [Theory]
    [MemberData(nameof(ServiceRegistrations))]
    public void EachServiceRegistration_SelectsOnlyItsRequestedStore(string registration)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);

        Assert.Same(builder, Register(builder, registration, Uri, "orders"));

        Assert.Equal(registration == nameof(MongoKaleidoServiceCollectionExtensions.AddMongoContextProvider), Registered<IProcessContextStore>(services) == typeof(MongoProcessContextStore));
        Assert.Equal(registration == nameof(MongoKaleidoServiceCollectionExtensions.AddMongoContextProvider), Registered<IProcessTransactions>(services) == typeof(MongoProcessTransactions));
        Assert.Equal(registration == nameof(MongoKaleidoServiceCollectionExtensions.AddMongoOutboxProvider), Registered<IKaleidoOutboxStore>(services) == typeof(MongoKaleidoOutboxStore));
        Assert.Equal(registration == nameof(MongoKaleidoServiceCollectionExtensions.AddMongoIdempotencyProvider), Registered<IProcessIdempotencyStore>(services) == typeof(MongoProcessIdempotencyStore));
        Assert.Single(services, x => x.ServiceType == typeof(MongoKaleidoDatabase));
    }

    [Fact]
    public void RepeatedServiceSelections_ShareOneDatabaseAndOneScopedSession()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);

        builder.AddMongoOutboxProvider(Uri, "orders").AddMongoContextProvider(Uri, "orders")
            .AddMongoIdempotencyProvider(Uri, "orders").AddMongoContextProvider(Uri, "orders");

        Assert.Single(services, x => x.ServiceType == typeof(MongoKaleidoDatabase));
        Assert.Single(services, x => x.ServiceType == typeof(MongoTransactionSession));
        Assert.Single(services, x => x.ServiceType == typeof(IMongoKaleidoTransaction));
    }

    [Fact]
    public void ContextProvider_ExposesTheSameSessionWithinAScope()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.AddLogging();
        CreateBuilder(services).AddMongoContextProvider(Uri, "orders");
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.Same(scope.ServiceProvider.GetRequiredService<MongoTransactionSession>(),
            scope.ServiceProvider.GetRequiredService<IMongoKaleidoTransaction>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void AddMongoProviders_WithoutNamedConnection_FailsBeforeRegistration(string? connection)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(services, connection).AddMongoProviders("service", "orders"));

        Assert.Equal(MongoDbErrorCodes.MissingConnectionString, exception.Code);
        Assert.Contains("ConnectionStrings:service", exception.Message, StringComparison.Ordinal);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ContextProvider_RejectsAnEmptyUriWithoutRegisteringAStore(string? connectionString)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateBuilder(services).AddMongoContextProvider(connectionString!, "orders"));

        Assert.Equal(MongoDbErrorCodes.InvalidConnectionString, exception.Code);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("mongodb://localhost:27017/?connectTimeoutMS=not-a-number")]
    [InlineData("mongodb://localhost:27017/?retryWrites=neither")]
    public void ContextProvider_RejectsInvalidMongoOptionValues(string uri)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateBuilder(services).AddMongoContextProvider(uri, "orders"));

        Assert.Equal(MongoDbErrorCodes.InvalidConnectionString, exception.Code);
        Assert.Empty(services);
    }

    [Theory]
    [MemberData(nameof(ServiceRegistrations))]
    public void ServiceRegistrations_RejectInvalidUriWithoutExposingSecrets(string registration)
    {
        var services = new ServiceCollection();
        const string invalid = "not-a-mongodb-uri/sensitive-marker";

        var exception = Assert.Throws<KaleidoConfigurationException>(() => Register(CreateBuilder(services), registration, invalid, "orders"));

        Assert.Equal(MongoDbErrorCodes.InvalidConnectionString, exception.Code);
        Assert.DoesNotContain("sensitive-marker", exception.Message, StringComparison.Ordinal);
        Assert.Empty(services);
    }

    [Theory]
    [MemberData(nameof(ServiceRegistrations))]
    public void ServiceRegistrations_RejectInvalidDatabaseNameBeforeRegistration(string registration)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() => Register(CreateBuilder(services), registration, Uri, "bad.name"));

        Assert.Equal(MongoDbErrorCodes.InvalidDatabaseName, exception.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void RegistryProvider_RejectsInvalidUriWithoutExposingCredentials()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateBuilder(services).AddMongoRegistryProvider("not-a-mongodb-uri/sensitive-marker", "control"));

        Assert.Equal(MongoDbErrorCodes.InvalidConnectionString, exception.Code);
        Assert.DoesNotContain("sensitive-marker", exception.Message, StringComparison.Ordinal);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("bad.name")]
    [InlineData("bad/name")]
    [InlineData("bad$name")]
    public void RegistryProvider_RejectsInvalidDatabaseNameBeforeRegistration(string name)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(services).AddMongoRegistryProvider(Uri, name));

        Assert.Equal(MongoDbErrorCodes.InvalidDatabaseName, exception.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void RegistryProvider_RejectsDatabaseNamesLongerThanMongoSupports()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
            CreateBuilder(services).AddMongoRegistryProvider(Uri, new string('a', 65)));

        Assert.Equal(MongoDbErrorCodes.InvalidDatabaseName, exception.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void RegistryProvider_RegistersOnlyAnIndependentAuthorityDatabase()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);

        Assert.Same(builder, builder.AddMongoRegistryProvider(Uri, "control"));
        Assert.Equal(typeof(MongoKaleidoRegistryStore), Registered<IKaleidoRegistryStore>(services));
        Assert.Null(Registered<IProcessContextStore>(services));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(MongoKaleidoDatabase));
        Assert.Single(services, x => x.ServiceType == typeof(MongoRegistryDatabase));
        Assert.Same(builder, builder.AddMongoRegistryProvider(Uri, "control"));
        Assert.Single(services, x => x.ServiceType == typeof(MongoRegistryDatabase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AuthorityAndService_DifferentUrisCannotUseTheSameDatabaseName(bool authorityFirst)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);
        if (authorityFirst)
        {
            builder.AddMongoRegistryProvider(OtherUri, "orders");
        }
        else
        {
            builder.AddMongoContextProvider(Uri, "orders");
        }

        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
        {
            if (authorityFirst)
            {
                builder.AddMongoOutboxProvider(Uri, "orders");
            }
            else
            {
                builder.AddMongoRegistryProvider(OtherUri, "orders");
            }
        });
        Assert.Equal(MongoDbErrorCodes.InvalidDatabaseName, exception.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AuthorityAndService_CannotSelectTheSameDatabaseInEitherOrder(bool authorityFirst)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);
        if (authorityFirst)
        {
            builder.AddMongoRegistryProvider(Uri, "orders");
        }
        else
        {
            builder.AddMongoContextProvider(Uri, "orders");
        }

        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
        {
            if (authorityFirst)
            {
                builder.AddMongoOutboxProvider(Uri, "orders");
            }
            else
            {
                builder.AddMongoRegistryProvider(Uri, "orders");
            }
        });

        Assert.Equal(MongoDbErrorCodes.InvalidDatabaseName, exception.Code);
        Assert.DoesNotContain("sensitive-marker", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServiceStores_RejectDifferentDatabaseSettingsWithoutExposingCredentials(bool differentUri)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services).AddMongoContextProvider(Uri, "orders");

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddMongoOutboxProvider(
            differentUri ? OtherUri : Uri, differentUri ? "orders" : "other"));

        Assert.Equal(MongoDbErrorCodes.ConnectionStringMismatch, exception.Code);
        Assert.DoesNotContain("sensitive-marker", exception.Message, StringComparison.Ordinal);
        Assert.Null(Registered<IKaleidoOutboxStore>(services));
    }

    [Fact]
    public void RegistryProvider_RejectsDifferentSettingsOnRepeatedSelection()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services).AddMongoRegistryProvider(Uri, "control");

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddMongoRegistryProvider(OtherUri, "control"));

        Assert.Equal(MongoDbErrorCodes.ConnectionStringMismatch, exception.Code);
        Assert.DoesNotContain("sensitive-marker", exception.Message, StringComparison.Ordinal);
        Assert.Single(services, x => x.ServiceType == typeof(MongoRegistryDatabase));
    }

    [Fact]
    public void HealthChecks_OnePerDatabase_AcrossAggregateAndRepeatedSelections()
    {
        var services = new ServiceCollection();
        AddProbeHostDependencies(services);
        var builder = CreateBuilder(services, Uri);
        builder.AddMongoProviders("service", "orders").AddMongoContextProvider(Uri, "orders")
            .AddMongoRegistryProvider(Uri, "control").AddMongoRegistryProvider(Uri, "control");
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        Assert.Single(registrations, x => x.Name == "kaleido-mongo-store");
        Assert.Single(registrations, x => x.Name == "kaleido-registry-store");
        Assert.Contains("ready", Assert.Single(registrations, x => x.Name == "kaleido-registry-store").Tags);
    }

    [Fact]
    public void RegistryHealthCheck_DoesNotReplaceAHostOwnedCheck()
    {
        var services = new ServiceCollection();
        AddProbeHostDependencies(services);
        services.AddHealthChecks().AddCheck("kaleido-registry-store", () => HealthCheckResult.Healthy());
        CreateBuilder(services).AddMongoRegistryProvider(Uri, "control");
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.Equal(2, provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Count(x => x.Name == "kaleido-registry-store"));
    }

    [Fact]
    public void RejectedSelection_DoesNotLeaveAHealthCheck()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.AddLogging();
        services.AddHealthChecks();
        services.AddScoped(_ => Mock.Of<IProcessContextStore>());
        Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(services).AddMongoContextProvider(Uri, "orders"));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.DoesNotContain(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations,
            x => x.Name == "kaleido-mongo-store");
    }

    [Fact]
    public void ContextProvider_RejectsCompetingStore()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Mock.Of<IProcessContextStore>());

        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(services).AddMongoContextProvider(Uri, "orders"));

        Assert.Equal(ConfigurationErrorCodes.ConflictingStore, exception.Code);
    }
}

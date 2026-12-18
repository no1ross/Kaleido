using Kaleido.Exceptions;
using Kaleido.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Kaleido.Provider.SQLite.UnitTests;

public sealed class SqliteKaleidoServiceCollectionExtensionsTests
    : Kaleido.UnitTests.SutFixture
{
    private const string Database = "Data Source=kaleido-health-unit;Mode=Memory;Cache=Shared";

    public static TheoryData<string> Registrations() => [nameof(SqliteKaleidoServiceCollectionExtensions.AddSqliteContextProvider), nameof(SqliteKaleidoServiceCollectionExtensions.AddSqliteOutboxProvider), nameof(SqliteKaleidoServiceCollectionExtensions.AddSqliteIdempotencyProvider)];

    private static IKaleidoBuilder Register(IKaleidoBuilder builder, string registration, string connectionString) =>
        registration switch
        {
            nameof(SqliteKaleidoServiceCollectionExtensions.AddSqliteContextProvider) => builder.AddSqliteContextProvider(connectionString),
            nameof(SqliteKaleidoServiceCollectionExtensions.AddSqliteOutboxProvider) => builder.AddSqliteOutboxProvider(connectionString),
            _ => builder.AddSqliteIdempotencyProvider(connectionString),
        };

    private static IKaleidoBuilder CreateBuilder(IServiceCollection services, IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var mock = new Mock<IKaleidoBuilder>();
        mock.SetupGet(x => x.Services).Returns(services);
        mock.SetupGet(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            configuration ?? new Dictionary<string, string?>()).Build());
        return mock.Object;
    }

    private static IKaleidoBuilder CreateConfiguredBuilder(IServiceCollection services) =>
        services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "test-svc",
            ServiceVersion = "1",
            Assemblies = [typeof(SqliteKaleidoServiceCollectionExtensionsTests).Assembly],
            TypeFilter = _ => false,
        });

    private static Type? Registered<TService>(IServiceCollection services) =>
        services.LastOrDefault(x => x.ServiceType == typeof(TService))?.ImplementationType;

    [Fact]
    public void AddSqliteProviders_WithANamedConnection_RegistersExactlyTheThreeServiceStores()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = Database });

        Assert.Same(builder, builder.AddSqliteProviders("orders"));
        Assert.Equal(typeof(SqliteProcessContextStore), Registered<IProcessContextStore>(services));
        Assert.Equal(typeof(SqliteProcessTransactions), Registered<IProcessTransactions>(services));
        Assert.Equal(typeof(SqliteKaleidoOutboxStore), Registered<IKaleidoOutboxStore>(services));
        Assert.Equal(typeof(SqliteProcessIdempotencyStore), Registered<IProcessIdempotencyStore>(services));
        Assert.Null(Registered<IKaleidoRegistryStore>(services));
        Assert.Single(services, x => x.ServiceType == typeof(SqliteKaleidoContextDbContext));
    }

    [Fact]
    public void AddSqliteProviders_BoundsTheDefaultBusyTimeout()
    {
        var services = new ServiceCollection();
        CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = Database })
            .AddSqliteProviders("orders");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>();

        Assert.Equal(10, Assert.IsType<SqliteConnection>(db.Database.GetDbConnection()).DefaultTimeout);
        Assert.Equal(10, db.Database.GetCommandTimeout());
    }

    [Fact]
    public void AddSqliteProviders_RespectsAnExplicitBusyTimeout()
    {
        var services = new ServiceCollection();
        CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = $"{Database};Default Timeout=2" })
            .AddSqliteProviders("orders");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>();

        Assert.Equal(2, Assert.IsType<SqliteConnection>(db.Database.GetDbConnection()).DefaultTimeout);
        Assert.Equal(2, db.Database.GetCommandTimeout());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrivateMemoryCannotSupportIndependentProviderHealthProbe(bool authority)
    {
        var builder = CreateBuilder(new ServiceCollection());
        var exception = Assert.Throws<KaleidoConfigurationException>(() =>
        {
            if (authority)
            {
                builder.AddSqliteRegistryProvider("Data Source=:memory:");
            }
            else
            {
                builder.AddSqliteOutboxProvider("Data Source=:memory:");
            }
        });

        Assert.Equal(SqliteErrorCodes.InvalidConnectionString, exception.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void AddSqliteProviders_WithoutANamedConnection_FailsBeforeRegistering(string? value)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = value });

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddSqliteProviders("orders"));

        Assert.Equal(SqliteErrorCodes.MissingConnectionString, exception.Code);
        Assert.Contains("ConnectionStrings:orders", exception.Message, StringComparison.Ordinal);
        Assert.Empty(services);
    }

    [Fact]
    public void AddSqliteProviders_WithAnInvalidNamedConnection_FailsBeforeRegistering()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = "NotAnOption=true" });

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddSqliteProviders("orders"));

        Assert.Equal(SqliteErrorCodes.InvalidConnectionString, exception.Code);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("Data Source=orders.db;Default Timeout=0")]
    [InlineData("Data Source=orders.db;Default Timeout=-1")]
    public void AddSqliteProviders_WithAnUnboundedTimeout_FailsBeforeRegisteringAnything(string connectionString)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = connectionString });

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddSqliteProviders("orders"));

        Assert.Equal(SqliteErrorCodes.InvalidConnectionString, exception.Code);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData("Data Source=orders.db;Mode=ReadOnly")]
    [InlineData("Data Source=file:orders.db?mode=ro")]
    [InlineData("Data Source=file:orders.db?immutable=1")]
    [InlineData("Data Source=file:orders-test?mode=memory&cache=shared")]
    public void AddSqliteProviders_WithAnUnsupportedMode_FailsBeforeRegisteringAnything(string connectionString)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, new Dictionary<string, string?> { ["ConnectionStrings:orders"] = connectionString });

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddSqliteProviders("orders"));

        Assert.Equal(SqliteErrorCodes.InvalidConnectionString, exception.Code);
        Assert.Empty(services);
    }

    [Theory]
    [MemberData(nameof(Registrations))]
    public void EachRegistration_WithAnInvalidConnectionString_FailsBeforeRegisteringAnything(string registration)
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<KaleidoConfigurationException>(() => Register(CreateBuilder(services), registration, "NotAnOption=true"));

        Assert.Equal(SqliteErrorCodes.InvalidConnectionString, exception.Code);
        Assert.Empty(services);
    }

    [Theory]
    [MemberData(nameof(Registrations))]
    public void EachRegistration_WithABlankConnectionString_FailsBeforeRegisteringAnything(string registration)
    {
        var services = new ServiceCollection();

        Assert.ThrowsAny<ArgumentException>(() => Register(CreateBuilder(services), registration, "  "));

        Assert.Empty(services);
    }

    // Each store on its own: only what was asked for is registered.
    [Fact]
    public void AddSqliteContextProvider_RegistersTheContextStoreAndTheTransactions_Only()
    {
        var services = new ServiceCollection();

        var builder = CreateBuilder(services);
        Assert.Same(builder, builder.AddSqliteContextProvider(Database));

        Assert.Equal(typeof(SqliteProcessContextStore), Registered<IProcessContextStore>(services));
        Assert.Equal(typeof(SqliteProcessTransactions), Registered<IProcessTransactions>(services));
        Assert.Equal(typeof(SqliteProcessTransaction), Registered<ISqliteKaleidoTransaction>(services));
        Assert.Null(Registered<IKaleidoOutboxStore>(services));
        Assert.Null(Registered<IProcessIdempotencyStore>(services));
    }

    [Fact]
    public void AddSqliteOutboxProvider_RegistersTheOutboxStore_Only()
    {
        var services = new ServiceCollection();

        CreateBuilder(services).AddSqliteOutboxProvider(Database);

        Assert.Equal(typeof(SqliteKaleidoOutboxStore), Registered<IKaleidoOutboxStore>(services));
        Assert.Null(Registered<IProcessContextStore>(services));
        Assert.Null(Registered<IProcessTransactions>(services));
    }

    [Fact]
    public void AddSqliteIdempotencyProvider_RegistersTheIdempotencyStore_Only()
    {
        var services = new ServiceCollection();

        CreateBuilder(services).AddSqliteIdempotencyProvider(Database);

        Assert.Equal(typeof(SqliteProcessIdempotencyStore), Registered<IProcessIdempotencyStore>(services));
        Assert.Null(Registered<IProcessContextStore>(services));
        Assert.Null(Registered<IKaleidoOutboxStore>(services));
    }

    [Fact]
    public void TheThreeRegistrations_ShareOneDatabase()
    {
        var services = new ServiceCollection();

        CreateBuilder(services).AddSqliteContextProvider(Database).AddSqliteOutboxProvider(Database).AddSqliteIdempotencyProvider(Database);

        Assert.Single(services, x => x.ServiceType == typeof(SqliteKaleidoContextDbContext));
    }

    [Theory]
    [MemberData(nameof(Registrations))]
    public void EachServiceChoice_RegistersOneReadyDatabaseCheck(string registration)
    {
        var services = new ServiceCollection();
        Register(CreateConfiguredBuilder(services), registration, Database);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var check = Assert.Single(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);
        Assert.Equal("kaleido-sqlite", check.Name);
        Assert.Contains("ready", check.Tags);
    }

    [Fact]
    public void RepeatedChoices_SharingOneDatabase_RegisterOnlyOneCheck()
    {
        var services = new ServiceCollection();
        var builder = CreateConfiguredBuilder(services);
        builder.AddSqliteOutboxProvider(Database).AddSqliteContextProvider(Database).AddSqliteIdempotencyProvider(Database);
        builder.AddSqliteOutboxProvider(Database);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);
    }

    [Fact]
    public void ARegistrationWithAnotherConnectionString_Fails()
    {
        var builder = CreateConfiguredBuilder(new ServiceCollection()).AddSqliteContextProvider(Database);

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddSqliteOutboxProvider("Data Source=other.db"));

        Assert.Equal(SqliteErrorCodes.ConnectionStringMismatch, exception.Code);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);
    }

    [Fact]
    public void AddSqliteContextProvider_WhenAnotherContextStoreIsRegistered_Fails()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Mock.Of<IProcessContextStore>());

        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(services).AddSqliteContextProvider(Database));

        Assert.Equal(ConfigurationErrorCodes.ConflictingStore, exception.Code);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(SqliteKaleidoDatabase));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(SqliteKaleidoContextDbContext));
    }

    [Fact]
    public void AddSqliteContextProvider_RejectsCompetingTransactionsBeforeAddingAHealthCheck()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Mock.Of<IProcessTransactions>());

        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(services).AddSqliteContextProvider(Database));

        Assert.Equal(ConfigurationErrorCodes.ConflictingStore, exception.Code);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(SqliteKaleidoDatabase));
    }

    [Fact]
    public void WhenResolved_TheStoresAndTransactionsShareTheRequestsDbContext_WithOneDatabaseHealthCheck()
    {
        var services = new ServiceCollection();
        services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "test-svc",
            ServiceVersion = "1",
            Assemblies = [typeof(SqliteKaleidoServiceCollectionExtensionsTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddEventing()
            .AddSqliteContextProvider(Database)
            .AddSqliteOutboxProvider(Database)
            .AddSqliteIdempotencyProvider(Database);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>();
        Assert.Equal("Microsoft.EntityFrameworkCore.Sqlite", dbContext.Database.ProviderName);
        var connection = new SqliteConnectionStringBuilder(dbContext.Database.GetConnectionString());
        Assert.Equal(new SqliteConnectionStringBuilder(Database).DataSource, connection.DataSource);
        Assert.Equal(10, connection.DefaultTimeout);
        Assert.IsType<SqliteProcessContextStore>(scope.ServiceProvider.GetRequiredService<IProcessContextStore>());
        Assert.IsType<SqliteKaleidoOutboxStore>(scope.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>());
        Assert.IsType<SqliteProcessIdempotencyStore>(scope.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>());
        Assert.IsType<SqliteProcessTransactions>(scope.ServiceProvider.GetRequiredService<IProcessTransactions>());

        var checks = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        Assert.Equal(["kaleido-outbox", "kaleido-sqlite"], checks.Select(x => x.Name));
    }

    // #553: the control registry's store, in the registry host's own database (no process store with it).
    [Fact]
    public void AddSqliteRegistryProvider_RegistersTheRegistryStore_OnItsOwnDatabase()
    {
        var services = new ServiceCollection();

        CreateConfiguredBuilder(services).AddSqliteRegistryProvider("Data Source=registry.db");

        Assert.Equal(typeof(SqliteKaleidoRegistryStore), Registered<IKaleidoRegistryStore>(services));
        Assert.Null(Registered<IProcessContextStore>(services));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SqliteKaleidoRegistryDbContext>();
        Assert.Equal("Data Source=registry.db", context.Database.GetConnectionString());
        Assert.IsType<SqliteKaleidoRegistryStore>(scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>());
        var check = Assert.Single(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);
        Assert.Equal("kaleido-registry-store", check.Name);
        Assert.Contains("ready", check.Tags);
    }

    [Theory]
    [InlineData("NotAnOption=true")]
    [InlineData("  ")]
    public void AddSqliteRegistryProvider_WithAnInvalidConnectionString_FailsBeforeRegisteringAnything(string connectionString)
    {
        var services = new ServiceCollection();

        Assert.ThrowsAny<Exception>(() => CreateBuilder(services).AddSqliteRegistryProvider(connectionString));

        Assert.Empty(services);
    }
}

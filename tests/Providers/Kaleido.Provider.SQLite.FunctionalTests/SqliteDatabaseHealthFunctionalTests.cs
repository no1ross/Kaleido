using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Kaleido.Provider.SQLite.FunctionalTests;

public sealed class SqliteDatabaseHealthFunctionalTests
{
    [Fact]
    public async Task SharedServiceDatabase_ReportsMissingSchemaForAnySelectedStore()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-health-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            var builder = services.AddKaleido(new ConfigurationBuilder().Build(), new()
            {
                ServiceName = "health-test",
                ServiceVersion = "1",
                Assemblies = [typeof(SqliteDatabaseHealthFunctionalTests).Assembly],
                TypeFilter = _ => false,
            });
            var connectionString = $"Data Source={path}";
            builder.AddSqliteContextProvider(connectionString).AddSqliteOutboxProvider(connectionString);
            using var provider = services.BuildServiceProvider();
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>();
                await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
                await db.Database.ExecuteSqlRawAsync("DROP TABLE \"OutboxEvents\"", TestContext.Current.CancellationToken);
            }

            Assert.Equal(HealthStatus.Unhealthy, (await provider.GetRequiredService<HealthCheckService>()
                .CheckHealthAsync(x => x.Name == "kaleido-sqlite", TestContext.Current.CancellationToken)).Status);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }

    [Theory]
    [InlineData("context")]
    [InlineData("outbox")]
    [InlineData("idempotency")]
    [InlineData("registry")]
    public async Task SelectedDatabase_IsReadyOnlyWhenItsSelectedSchemaExists(string choice)
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-health-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            var builder = services.AddKaleido(new ConfigurationBuilder().Build(), new()
            {
                ServiceName = "health-test",
                ServiceVersion = "1",
                Assemblies = [typeof(SqliteDatabaseHealthFunctionalTests).Assembly],
                TypeFilter = _ => false,
            });
            var connectionString = $"Data Source={path}";
            switch (choice)
            {
                case "context": builder.AddSqliteContextProvider(connectionString); break;
                case "outbox": builder.AddSqliteOutboxProvider(connectionString); break;
                case "idempotency": builder.AddSqliteIdempotencyProvider(connectionString); break;
                default: builder.AddSqliteRegistryProvider(connectionString); break;
            }

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            var registration = Assert.Single(provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations);
            Assert.Equal(TimeSpan.FromSeconds(2), registration.Timeout);
            Assert.Equal(HealthStatus.Unhealthy, (await provider.GetRequiredService<HealthCheckService>()
                .CheckHealthAsync(x => x.Name == registration.Name, TestContext.Current.CancellationToken)).Status);

            using (var scope = provider.CreateScope())
            {
                if (choice == "registry")
                {
                    await scope.ServiceProvider.GetRequiredService<SqliteKaleidoRegistryDbContext>()
                        .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
                }
                else
                {
                    await scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>()
                        .Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
                }
            }

            Assert.Equal(HealthStatus.Healthy, (await provider.GetRequiredService<HealthCheckService>()
                .CheckHealthAsync(x => x.Name == registration.Name, TestContext.Current.CancellationToken)).Status);

            var dropTable = choice switch
            {
                "context" => "DROP TABLE \"ProcessContexts\"",
                "outbox" => "DROP TABLE \"OutboxEvents\"",
                "idempotency" => "DROP TABLE \"IdempotentResults\"",
                _ => "DROP TABLE \"RegistryRegistrations\"",
            };
            using (var scope = provider.CreateScope())
            {
                var database = choice == "registry"
                    ? scope.ServiceProvider.GetRequiredService<SqliteKaleidoRegistryDbContext>().Database
                    : scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>().Database;
                await database.ExecuteSqlRawAsync(dropTable, TestContext.Current.CancellationToken);
            }

            Assert.Equal(HealthStatus.Unhealthy, (await provider.GetRequiredService<HealthCheckService>()
                .CheckHealthAsync(x => x.Name == registration.Name, TestContext.Current.CancellationToken)).Status);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                File.Delete(path + suffix);
            }
        }
    }
}

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.SQLite.UnitTests;

public sealed class SqliteDatabaseHealthCheckTests : Kaleido.UnitTests.SutFixture
{
    private static SqliteDatabaseHealthCheck CreateSut(string connectionString,
        string table = "ProcessContexts", string column = "TargetProcessorVersion") =>
        new(connectionString, [(table, column)]);

    [Fact]
    public async Task MissingSelectedSchema_FailsWithoutReturningConnectionDetails()
    {
        const string database = "Data Source=:memory:;Password=secret-health-value";
        var result = await CreateSut(database).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.DoesNotContain("secret-health-value", result.Description, StringComparison.Ordinal);
        Assert.Null(result.Exception);
    }

    [Fact]
    public async Task UnrecognizedSchemaIdentifier_IsNotInterpolatedOrExposed()
    {
        var result = await CreateSut("Data Source=:memory:", "private-secret\"; DROP TABLE ProcessContexts; --")
            .CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.DoesNotContain("private-secret", result.Description, StringComparison.Ordinal);
        Assert.Null(result.Exception);
    }

    [Fact]
    public async Task CallerCancellation_IsNotReportedAsADatabaseFailure()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateSut("Data Source=:memory:").CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }
}

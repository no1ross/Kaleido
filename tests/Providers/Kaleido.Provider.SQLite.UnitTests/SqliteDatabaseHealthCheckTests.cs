using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.SQLite.UnitTests;

public sealed class SqliteDatabaseHealthCheckTests : Kaleido.UnitTests.SutFixture
{
    private static SqliteDatabaseHealthCheck CreateSut(string connectionString) =>
        new(connectionString, [("ProcessContexts", "TargetProcessorVersion")]);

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
    public async Task CallerCancellation_IsNotReportedAsADatabaseFailure()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateSut("Data Source=:memory:").CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }
}

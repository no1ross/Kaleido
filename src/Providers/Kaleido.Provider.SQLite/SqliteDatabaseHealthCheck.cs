using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.SQLite;

internal sealed class SqliteDatabaseHealthCheck(string connectionString,
    IReadOnlyCollection<(string Table, string Column)> checks) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            var settings = new SqliteConnectionStringBuilder(connectionString)
            {
                DefaultTimeout = 1,
                Pooling = false,
            };
            if (settings.Mode != SqliteOpenMode.Memory && !string.Equals(settings.DataSource, ":memory:", StringComparison.Ordinal))
            {
                settings.Mode = SqliteOpenMode.ReadOnly;
            }

            await using var connection = new SqliteConnection(settings.ToString());
            await connection.OpenAsync(timeout.Token);
            foreach (var (table, column) in checks)
            {
                await using var command = connection.CreateCommand();
                command.CommandTimeout = 1;
                command.CommandText = $"SELECT {column} FROM \"{table}\" LIMIT 1";
                await command.ExecuteScalarAsync(timeout.Token);
            }
            return HealthCheckResult.Healthy("The SQLite database and selected store schema answer.");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("The SQLite database or selected store schema is unavailable.");
        }
    }
}

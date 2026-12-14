using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kaleido.Provider.SQLite;

internal sealed class SqliteDatabaseConnectionInterceptor : DbConnectionInterceptor, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly bool _memory;
    private readonly bool _sharedMemory;
    private SqliteConnection? _keeper;
    private bool _walInitialized;

    public SqliteDatabaseConnectionInterceptor(string connectionString)
    {
        var settings = new SqliteConnectionStringBuilder(connectionString);
        _memory = settings.Mode == SqliteOpenMode.Memory || string.Equals(settings.DataSource, ":memory:", StringComparison.Ordinal);
        _sharedMemory = settings.Mode == SqliteOpenMode.Memory && settings.Cache == SqliteCacheMode.Shared
            && !string.Equals(settings.DataSource, ":memory:", StringComparison.Ordinal);
        if (_sharedMemory)
        {
            settings.Pooling = false;
        }

        var configured = new DbConnectionStringBuilder { ConnectionString = connectionString };
        if (!configured.ContainsKey("Default Timeout"))
        {
            settings.DefaultTimeout = 10;
        }

        ConnectionString = settings.ToString();
        CommandTimeout = settings.DefaultTimeout;
    }

    internal string ConnectionString { get; }

    internal int CommandTimeout { get; }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        _gate.Wait();
        try
        {
            if (_sharedMemory)
            {
                _keeper ??= new SqliteConnection(ConnectionString);
                if (_keeper.State != System.Data.ConnectionState.Open)
                {
                    _keeper.Open();
                }
            }
            else if (!_memory && !_walInitialized)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=WAL";
                RequireWal(command.ExecuteScalar());
                _walInitialized = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_sharedMemory)
            {
                _keeper ??= new SqliteConnection(ConnectionString);
                if (_keeper.State != System.Data.ConnectionState.Open)
                {
                    await _keeper.OpenAsync(cancellationToken);
                }
            }
            else if (!_memory && !_walInitialized)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA journal_mode=WAL";
                RequireWal(await command.ExecuteScalarAsync(cancellationToken));
                _walInitialized = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static void RequireWal(object? journalMode)
    {
        if (journalMode is not string mode || !string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new KaleidoConfigurationException(SqliteErrorCodes.InvalidConnectionString,
                "The SQLite service store requires a writable local file supporting WAL.");
        }
    }

    public void Dispose()
    {
        _keeper?.Dispose();
        _gate.Dispose();
    }
}

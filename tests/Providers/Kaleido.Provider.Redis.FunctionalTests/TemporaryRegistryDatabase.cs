using Microsoft.Data.Sqlite;

namespace Kaleido.Provider.Redis.FunctionalTests;

internal sealed class TemporaryRegistryDatabase : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kaleido-redis-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(Path);
    }
}

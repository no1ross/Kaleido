using Microsoft.Data.Sqlite;

namespace Kaleido.Provider.SQLite.UnitTests;

public sealed class SqliteDatabaseConnectionInterceptorTests : Kaleido.UnitTests.SutFixture
{
    private static SqliteDatabaseConnectionInterceptor CreateSut(string connectionString) => new(connectionString);

    [Fact]
    public void FileConnection_BoundsTheDefaultTimeout()
    {
        using var sut = CreateSut("Data Source=provider.db;Pooling=False");

        Assert.Equal(10, sut.CommandTimeout);
        Assert.Equal(10, new SqliteConnectionStringBuilder(sut.ConnectionString).DefaultTimeout);
    }

    [Fact]
    public void NamedSharedMemory_DisablesPoolingAndKeepsAnExplicitTimeout()
    {
        using var sut = CreateSut("Data Source=shared;Mode=Memory;Cache=Shared;Default Timeout=2");
        var settings = new SqliteConnectionStringBuilder(sut.ConnectionString);

        Assert.False(settings.Pooling);
        Assert.Equal(2, sut.CommandTimeout);
    }
}

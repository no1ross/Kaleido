using System.Collections.Concurrent;
using System.Data.Common;
using Kaleido.Guide.Examples.GettingStarted;
using Kaleido.Guide.Examples.Persistence;
using Kaleido.Guide.Examples.Queries;
using Kaleido.Queryable.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.AspNet.FunctionalTests.Guide;

public sealed class GuideEfCoreExecutorFunctionalTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EfQuery_CountsInTheDatabaseAndMaterializesOnlyThePage()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Cancel);
        var commands = new ConcurrentQueue<string>();
        var options = new DbContextOptionsBuilder<OrdersDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(new CommandRecorder(commands))
            .Options;
        await using var db = new OrdersDbContext(options);
        await db.Database.EnsureCreatedAsync(Cancel);
        db.Processes.AddRange(Enumerable.Range(1, 3).Select(index => new ProcessRow
        {
            ProcessorName = "orders",
            ProcessorVersion = "1",
            ProcessId = Guid.NewGuid(),
            Version = index,
            State = "open",
        }));
        await db.SaveChangesAsync(Cancel);
        commands.Clear();
        var executor = new EfCoreQueryContextExecutor<ProcessRow>();
        var query = db.Processes.AsNoTracking().Where(row => row.State == "open").OrderBy(row => row.Version);

        var page = await executor.ToListAsync(executor.ApplyPage(query, 2, 0), Cancel);
        var total = await executor.CountAsync(query, Cancel);

        Assert.Equal([1L, 2L], page.Select(row => row.Version));
        Assert.Equal(3, total);
        Assert.Contains(commands, text => text.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(commands, text => text.Contains("LIMIT", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InMemoryQuery_UsesLinqAndHonorsCancellation()
    {
        var executor = new EfCoreQueryContextExecutor<ProcessRow>();
        var query = Enumerable.Range(1, 3).Select(index => new ProcessRow { Version = index }).AsQueryable();

        var page = await executor.ToListAsync(executor.ApplyPage(query, 2, 1), Cancel);
        var total = await executor.CountAsync(query, Cancel);

        Assert.Equal([2L, 3L], page.Select(row => row.Version));
        Assert.Equal(3, total);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.CountAsync(query, new CancellationToken(canceled: true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ToListAsync(query, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HostRegistrationWinsBeforeOrAfterAddQueryable(bool before)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<OrderBook>();
        if (before)
        {
            OrdersService.AddEfCoreQueryExecutor(services);
        }

        services.AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "orders",
            ServiceVersion = "1",
            Assemblies = [typeof(OrderSource).Assembly],
            TypeFilter = type => type == typeof(OrderSource),
        }).AddEventing().AddQueryable().AddInMemoryOutboxProvider();
        if (!before)
        {
            OrdersService.AddEfCoreQueryExecutor(services);
        }

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.IsType<EfCoreQueryContextExecutor<OrderQueryContext>>(provider.GetRequiredService<IQueryContextExecutor<OrderQueryContext>>());
    }

    private sealed class CommandRecorder(ConcurrentQueue<string> commands) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            commands.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}

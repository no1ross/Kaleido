using System.Net;
using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Provider.SQLite;
using Kaleido.Server;
using Kaleido.Transport.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Data.Sqlite;

namespace Kaleido.Registry.Router.FunctionalTests;

public sealed class MultiNodeRouterFunctionalTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoRouterNodes_ConvergeAfterViewTtlAndKeepUnavailableApprovedRoutesAcrossRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kaleido-router-{Guid.NewGuid():N}.db");
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        try
        {
            await ExerciseNodesAsync(path, time);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Delete(path);
                    break;
                }
                catch (IOException) when (attempt < 20)
                {
                    await Task.Delay(50, Cancel);
                }
            }
        }
    }

    private static async Task ExerciseNodesAsync(string path, FakeTimeProvider time)
    {
        await using var nodeA = await StartNodeAsync(path, time);
        await using var nodeB = await StartNodeAsync(path, time);
        var routerA = nodeA.Services.GetRequiredService<RegistryRouterProxyConfigProvider>();
        var routerB = nodeB.Services.GetRequiredService<RegistryRouterProxyConfigProvider>();
        await routerB.RefreshAsync(Cancel);
        Assert.Empty(routerB.GetConfig().Routes);

        var registration = new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Service = new ServiceReference { Name = "catalog", Version = "1" },
            BuildVersion = "1.0.0",
            InstanceId = Guid.NewGuid(),
            Queryables = [new QueryableDefinition
            {
                Id = "items",
                Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/items/query" }],
            }],
        };
        using var client = nodeA.GetTestClient();
        using var published = await client.PostAsJsonAsync("/registry/instances", registration, KaleidoJsonOptions.Options, Cancel);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        await routerA.RefreshAsync(Cancel);
        Assert.Single(routerA.GetConfig().Routes);
        await routerB.RefreshAsync(Cancel);
        Assert.Empty(routerB.GetConfig().Routes);

        time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        await routerB.RefreshAsync(Cancel);
        Assert.Equal("/queryable/items/query", Assert.Single(routerB.GetConfig().Routes).Match.Path);
        var nextBuild = registration with
        {
            BuildVersion = "2.0.0",
            InstanceId = Guid.NewGuid(),
            Queryables = [new QueryableDefinition
            {
                Id = "items",
                Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/items/v2/query" }],
            }],
        };
        using var rolled = await client.PostAsJsonAsync("/registry/instances", nextBuild, KaleidoJsonOptions.Options, Cancel);
        Assert.Equal(HttpStatusCode.OK, rolled.StatusCode);
        await routerA.RefreshAsync(Cancel);
        Assert.Empty(routerA.GetConfig().Routes);

        using var removed = await client.DeleteAsync($"/registry/instances/{registration.InstanceId:D}", Cancel);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await routerA.RefreshAsync(Cancel);
        Assert.Equal("/queryable/items/v2/query", Assert.Single(routerA.GetConfig().Routes).Match.Path);
        time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        await routerB.RefreshAsync(Cancel);
        Assert.Equal("/queryable/items/v2/query", Assert.Single(routerB.GetConfig().Routes).Match.Path);
        using var heartbeat = await client.PutAsJsonAsync($"/registry/instances/{nextBuild.InstanceId:D}/heartbeat",
            new RegistryHeartbeat { Contract = registration.Contract, Healthy = false }, KaleidoJsonOptions.Options, Cancel);
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        await routerA.RefreshAsync(Cancel);
        Assert.Equal("/queryable/items/v2/query", Assert.Single(routerA.GetConfig().Routes).Match.Path);
        await nodeB.StopAsync(Cancel);

        await using var restarted = await StartNodeAsync(path, time);
        var routerRestarted = restarted.Services.GetRequiredService<RegistryRouterProxyConfigProvider>();
        await routerRestarted.RefreshAsync(Cancel);
        Assert.Equal("/queryable/items/v2/query", Assert.Single(routerRestarted.GetConfig().Routes).Match.Path);
        await restarted.StopAsync(Cancel);
        await nodeA.StopAsync(Cancel);
    }

    private static async Task<WebApplication> StartNodeAsync(string path, FakeTimeProvider time)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.Configure<MemoryCacheOptions>(options => options.Clock = new RouterClock(time));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(MultiNodeRouterFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistryRouter(new()
        {
            Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://catalog.test/" }],
        }, serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddSqliteRegistryProvider($"Data Source={path};Pooling=False");
        var app = builder.Build();
        app.MapKaleidoRegistryRouter();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SqliteKaleidoRegistryDbContext>().Database.EnsureCreatedAsync(Cancel);
        await app.StartAsync(Cancel);
        return app;
    }

    private sealed class RouterClock(FakeTimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
}

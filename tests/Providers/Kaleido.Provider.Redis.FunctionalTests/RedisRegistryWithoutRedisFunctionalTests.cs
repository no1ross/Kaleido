using System.Net;
using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Provider.Redis.FunctionalTests;

public sealed class RedisRegistryWithoutRedisFunctionalTests
{
    [Fact]
    public async Task CentralAuthority_OperatesWithoutAConfiguredRedisProvider()
    {
        using var database = new TemporaryRegistryDatabase();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await RedisRegistryTestHost.StartAsync(database.Path, time, $"kaleido:local:{Guid.NewGuid():N}");
        Assert.Null(app.Services.GetService<IDistributedCache>());
        using var client = app.GetTestClient();
        using var registered = await client.PostAsJsonAsync("/registry/instances",
            RedisRegistryTestHost.Registration(Guid.NewGuid()), KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var response = await client.GetAsync("/registry", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("orders", Assert.Single(Assert.Single(Assert.IsType<RegistryDocument>(document).Services).Queryables).Id);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }
}

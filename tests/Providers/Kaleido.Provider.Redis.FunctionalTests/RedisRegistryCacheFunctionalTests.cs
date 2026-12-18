using System.Net;
using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;

namespace Kaleido.Provider.Redis.FunctionalTests;

[Collection(RedisContainerFixture.Collection)]
public sealed class RedisRegistryCacheFunctionalTests(RedisContainerFixture fixture)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoAuthorityNodes_ReuseARealRedisViewWhenTheSecondStoreCannotBeRead()
    {
        using var database = new TemporaryRegistryDatabase();
        var prefix = $"kaleido:test:{Guid.NewGuid():N}";
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var offline = new Mock<IKaleidoRegistryStore>();
        offline.Setup(store => store.ReadAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("authority store read unavailable"));
        offline.Setup(store => store.TouchWatchAsync(It.IsAny<DateTimeOffset>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(time.GetUtcNow());
        offline.Setup(store => store.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<RegistryDocument>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        offline.Setup(store => store.SaveInstanceAsync(It.IsAny<RegistryInstanceRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        offline.Setup(store => store.GetOrSetCurrentVersionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string version, CancellationToken _) => version);
        await using var first = await RedisRegistryTestHost.StartAsync(database.Path, time, prefix, fixture.ConnectionString);
        await using var second = await RedisRegistryTestHost.StartAsync(database.Path, time, prefix, fixture.ConnectionString, offline.Object);
        using var multiplexer = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        await multiplexer.GetDatabase().ExecuteAsync("CONFIG", "SET", "notify-keyspace-events", "KEA");
        var viewKey = $"{prefix}:view:1";
        var viewWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await multiplexer.GetSubscriber().SubscribeAsync(RedisChannel.Literal($"__keyspace@0__:{viewKey}"),
            (_, _) => viewWritten.TrySetResult());
        using var firstClient = first.GetTestClient();
        using var secondClient = second.GetTestClient();
        var registration = RedisRegistryTestHost.Registration(Guid.NewGuid());
        await RegisterAsync(firstClient, registration);
        await RegisterAsync(secondClient, registration);

        var original = await ReadAsync(firstClient);
        await viewWritten.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        Assert.True(await multiplexer.GetDatabase().KeyExistsAsync(viewKey));
        var shared = await ReadAsync(secondClient);

        Assert.Equal(original.Snapshot.Revision, shared.Snapshot.Revision);
        Assert.Equal(original.Snapshot.GeneratedAt, shared.Snapshot.GeneratedAt);
        Assert.Equal("orders", Assert.Single(Assert.Single(shared.Services).Queryables).Id);
        await second.StopAsync(Cancel);
        await first.StopAsync(Cancel);
    }

    [Fact]
    public async Task EvictedView_RebuildsFromDurableStoreWithoutReusingAnOldSnapshot()
    {
        using var database = new TemporaryRegistryDatabase();
        var prefix = $"kaleido:test:{Guid.NewGuid():N}";
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await RedisRegistryTestHost.StartAsync(database.Path, time, prefix, fixture.ConnectionString);
        using var client = app.GetTestClient();
        await RegisterAsync(client, RedisRegistryTestHost.Registration(Guid.NewGuid()));
        var before = await ReadAsync(client);
        using var multiplexer = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        var redis = multiplexer.GetDatabase();
        var viewKey = $"{prefix}:view:1";
        var viewTtl = await redis.KeyTimeToLiveAsync(viewKey);
        var capabilityTtl = await redis.KeyTimeToLiveAsync($"{prefix}:capabilities:catalog@1@build-1");
        Assert.NotNull(viewTtl);
        Assert.InRange(viewTtl.Value, TimeSpan.FromTicks(1), TimeSpan.FromMinutes(1));
        Assert.NotNull(capabilityTtl);
        Assert.InRange(capabilityTtl.Value, TimeSpan.FromTicks(1), TimeSpan.FromHours(1));
        Assert.True(await redis.KeyDeleteAsync(viewKey));
        time.Advance(TimeSpan.FromSeconds(2) + TimeSpan.FromTicks(1));

        var after = await ReadAsync(client);

        Assert.Equal(before.Snapshot.Revision, after.Snapshot.Revision);
        Assert.NotEqual(before.Snapshot.GeneratedAt, after.Snapshot.GeneratedAt);
        Assert.Equal("orders", Assert.Single(Assert.Single(after.Services).Queryables).Id);
        await app.StopAsync(Cancel);
    }

    [Fact]
    public async Task DifferentRegistryPrefixes_NeverShareDerivedViews()
    {
        using var firstDatabase = new TemporaryRegistryDatabase();
        using var secondDatabase = new TemporaryRegistryDatabase();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var first = await RedisRegistryTestHost.StartAsync(firstDatabase.Path, time,
            $"kaleido:one:{Guid.NewGuid():N}", fixture.ConnectionString);
        await using var second = await RedisRegistryTestHost.StartAsync(secondDatabase.Path, time,
            $"kaleido:two:{Guid.NewGuid():N}", fixture.ConnectionString);
        using var firstClient = first.GetTestClient();
        using var secondClient = second.GetTestClient();
        await RegisterAsync(firstClient, RedisRegistryTestHost.Registration(Guid.NewGuid()));
        Assert.Single((await ReadAsync(firstClient)).Services);

        Assert.Empty((await ReadAsync(secondClient)).Services);
        await RegisterAsync(secondClient, RedisRegistryTestHost.Registration(Guid.NewGuid(), "billing"));
        Assert.Equal("billing", Assert.Single((await ReadAsync(secondClient)).Services).Id.Name);
        Assert.Equal("catalog", Assert.Single((await ReadAsync(firstClient)).Services).Id.Name);
        await second.StopAsync(Cancel);
        await first.StopAsync(Cancel);
    }

    [Fact]
    public async Task RedisBackedView_NeverSharesACallersFilteredETagOrCapabilities()
    {
        using var database = new TemporaryRegistryDatabase();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await RedisRegistryTestHost.StartAsync(database.Path, time,
            $"kaleido:callers:{Guid.NewGuid():N}", fixture.ConnectionString, enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = RedisRegistryTestHost.Registration(Guid.NewGuid()) with
        {
            Queryables =
            [
                new QueryableDefinition
                {
                    Id = "public",
                    Access = new AccessDefinition { Mode = "anonymous" },
                    Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/public/query" }],
                },
                new QueryableDefinition
                {
                    Id = "protected",
                    Access = new AccessDefinition
                    {
                        Mode = "restricted",
                        Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["radiology"] }],
                    },
                    Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/protected/query" }],
                },
            ],
        };
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, Cancel);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var privileged = new HttpRequestMessage(HttpMethod.Get, "/registry");
        privileged.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["radiology"]));
        using var visible = await client.SendAsync(privileged, Cancel);
        Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
        Assert.NotNull(visible.Headers.ETag);
        var full = Assert.IsType<RegistryDocument>(await visible.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, Cancel));
        Assert.Equal(2, Assert.Single(full.Services).Queryables.Count);

        using var restricted = new HttpRequestMessage(HttpMethod.Get, "/registry");
        restricted.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        restricted.Headers.IfNoneMatch.Add(visible.Headers.ETag);
        using var limited = await client.SendAsync(restricted, Cancel);
        Assert.Equal(HttpStatusCode.OK, limited.StatusCode);
        var filtered = Assert.IsType<RegistryDocument>(await limited.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, Cancel));
        Assert.Equal("public", Assert.Single(Assert.Single(filtered.Services).Queryables).Id);
        Assert.NotEqual(visible.Headers.ETag, limited.Headers.ETag);
        Assert.NotNull(limited.Headers.ETag);

        using var sameCaller = new HttpRequestMessage(HttpMethod.Get, "/registry");
        sameCaller.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        sameCaller.Headers.IfNoneMatch.Add(limited.Headers.ETag);
        using var unchanged = await client.SendAsync(sameCaller, Cancel);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        await app.StopAsync(Cancel);
    }

    [Fact]
    public async Task StoppedRedis_FallsBackToTheAuthoritativeStoreAfterLocalViewExpiry()
    {
        await using var redis = RedisContainerFixture.CreateContainer();
        await redis.StartAsync(Cancel);
        using var database = new TemporaryRegistryDatabase();
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var connection = redis.GetConnectionString() + ",abortConnect=false,connectTimeout=2000,asyncTimeout=1000,syncTimeout=1000,connectRetry=1";
        var prefix = $"kaleido:outage:{Guid.NewGuid():N}";
        await using var app = await RedisRegistryTestHost.StartAsync(database.Path, time, prefix, connection);
        using var client = app.GetTestClient();
        await RegisterAsync(client, RedisRegistryTestHost.Registration(Guid.NewGuid()));
        await RegisterAsync(client, RedisRegistryTestHost.Registration(Guid.NewGuid(), version: "2"));
        var before = await ReadAsync(client);
        await redis.StopAsync(Cancel);
        time.Advance(TimeSpan.FromSeconds(2) + TimeSpan.FromTicks(1));

        var after = await ReadAsync(client);

        Assert.Equal(before.Snapshot.Revision, after.Snapshot.Revision);
        Assert.NotEqual(before.Snapshot.GeneratedAt, after.Snapshot.GeneratedAt);
        Assert.Equal(["1", "2"], after.Services.Select(service => service.Id.Version).Order(StringComparer.Ordinal));
        using var response = await client.GetAsync("/registry/status", Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = Assert.IsType<RegistryStatusDocument>(await response.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, Cancel));
        Assert.True(Assert.Single(status.Services, service => service.Service.Version == "1").IsCurrent);
        Assert.False(Assert.Single(status.Services, service => service.Service.Version == "2").IsCurrent);
        await using (var offlineStart = await RedisRegistryTestHost.StartAsync(database.Path, time, prefix, connection))
        using (var offlineClient = offlineStart.GetTestClient())
        {
            Assert.Equal(["1", "2"], (await ReadAsync(offlineClient)).Services
                .Select(service => service.Id.Version).Order(StringComparer.Ordinal));
            await offlineStart.StopAsync(Cancel);
        }

        await redis.StartAsync(Cancel);
        using var multiplexer = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        await multiplexer.GetDatabase().KeyDeleteAsync($"{prefix}:view");
        await using var restarted = await RedisRegistryTestHost.StartAsync(database.Path, time, prefix, redis.GetConnectionString());
        using var restartedClient = restarted.GetTestClient();
        var restored = await ReadAsync(restartedClient);
        Assert.Equal(["1", "2"], restored.Services.Select(service => service.Id.Version).Order(StringComparer.Ordinal));
        Assert.True(await multiplexer.GetDatabase().KeyExistsAsync($"{prefix}:view"));
        time.Advance(TimeSpan.FromSeconds(2) + TimeSpan.FromTicks(1));
        var originalRecovered = await ReadAsync(client);
        Assert.Equal(["1", "2"], originalRecovered.Services.Select(service => service.Id.Version).Order(StringComparer.Ordinal));
        await restarted.StopAsync(Cancel);
        await app.StopAsync(Cancel);
    }

    private static async Task RegisterAsync(HttpClient client, RegistryRegistration registration)
    {
        using var response = await client.PostAsJsonAsync("/registry/instances", registration, KaleidoJsonOptions.Options, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<RegistryDocument> ReadAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/registry", Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, Cancel));
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.Redis;

namespace Kaleido.Provider.Redis.FunctionalTests;

public sealed class RedisContainerFixture : IAsyncLifetime
{
    public const string Collection = "redis-cache";
    public const string Image = "redis:7.4.7@sha256:28bd5e15c3674c48a472a3dd475ba446d0a3cd876e7addb988b5840a286b2256";

    private readonly RedisContainer _container = CreateContainer();

    public static RedisContainer CreateContainer() => new RedisBuilder(Image)
        .WithLogger(NullLogger.Instance)
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync() => await _container.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

[CollectionDefinition(RedisContainerFixture.Collection)]
public sealed class RedisCacheCollection : ICollectionFixture<RedisContainerFixture>;

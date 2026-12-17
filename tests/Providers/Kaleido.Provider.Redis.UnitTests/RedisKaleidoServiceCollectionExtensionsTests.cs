using Kaleido.Exceptions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Kaleido.Provider.Redis.UnitTests;

public sealed class RedisKaleidoServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private static IKaleidoBuilder CreateBuilder(IServiceCollection services, string? connection = null, bool authority = true)
    {
        if (authority)
        {
            services.AddLogging();
            services.AddSingleton(new KaleidoRegistryOptions());
        }

        var builder = new Mock<IKaleidoBuilder>();
        builder.SetupGet(x => x.Services).Returns(services);
        builder.SetupGet(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:cache"] = connection,
                ["ConnectionStrings:other"] = "localhost:6380",
            }).Build());
        return builder.Object;
    }

    [Fact]
    public void AddRedisCache_RegistersOnlyAnOptionalDistributedCache()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, "localhost:6379");

        Assert.Same(builder, builder.AddRedisCache("cache"));
        var registration = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
        Assert.NotNull(registration.ImplementationType);
        Assert.Equal(typeof(RedisCache).Assembly, registration.ImplementationType.Assembly);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IKaleidoRegistryStore));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Equal(typeof(RedisCache).Assembly, provider.GetRequiredService<IDistributedCache>().GetType().Assembly);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void AddRedisCache_WithMissingNamedConnection_FailsBeforeChangingServices(string? connection)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, connection);

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("cache"));

        Assert.Equal(RedisErrorCodes.MissingConnectionString, exception.Code);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
    }

    [Theory]
    [InlineData("password=sensitive-marker")]
    [InlineData("localhost:6379,notAnOption=sensitive-marker")]
    public void AddRedisCache_WithInvalidConfiguration_FailsWithoutExposingTheValue(string connection)
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, connection);

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("cache"));

        Assert.Equal(RedisErrorCodes.InvalidConnectionString, exception.Code);
        Assert.DoesNotContain("sensitive-marker", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
    }

    [Fact]
    public void AddRedisCache_WithoutCentralAuthority_IsRejected()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, "localhost:6379", authority: false);

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("cache"));

        Assert.Equal(RedisErrorCodes.RequiresAuthority, exception.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void AddRedisCache_RepeatedWithTheSameSettings_IsIdempotent()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, "localhost:6379");

        builder.AddRedisCache("cache").AddRedisCache("cache");

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
        Assert.Single(CacheChecks(services));
    }

    [Fact]
    public void AddRedisCache_RepeatedAfterTheSelectedCacheWasReplaced_FailsClosed()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, "localhost:6379");
        builder.AddRedisCache("cache");
        services.Replace(ServiceDescriptor.Singleton<IDistributedCache, MemoryDistributedCache>());

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("cache"));

        Assert.Equal(RedisErrorCodes.ConflictingCache, exception.Code);
        Assert.Equal(typeof(MemoryDistributedCache), Assert.Single(services, descriptor =>
            descriptor.ServiceType == typeof(IDistributedCache)).ImplementationType);
    }

    [Fact]
    public void AddRedisCache_SelectionMarkerNeverRetainsTheRawCredential()
    {
        var services = new ServiceCollection();
        var password = Guid.NewGuid().ToString("N");
        CreateBuilder(services, $"localhost:6379,password={password}").AddRedisCache("cache");

        var selection = Assert.Single(services.Select(x => x.ImplementationInstance).OfType<RedisCacheSelection>());

        Assert.False(selection.ToString().Contains(password, StringComparison.Ordinal));
    }

    [Fact]
    public void AddRedisCache_WithDifferentSettings_DoesNotReplaceTheFirstCache()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, "localhost:6379");
        builder.AddRedisCache("cache");

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("other"));

        Assert.Equal(RedisErrorCodes.ConflictingCache, exception.Code);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
    }

    [Fact]
    public void AddRedisCache_CheckIsNonReadyAndAbsentOnConflict()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services, "localhost:6379");
        builder.AddRedisCache("cache");

        var check = Assert.Single(CacheChecks(services));
        Assert.DoesNotContain("ready", check.Tags);
        Assert.Contains("cache", check.Tags);
        Assert.Equal(TimeSpan.FromSeconds(2), check.Timeout);
        Assert.Equal(HealthStatus.Degraded, check.FailureStatus);
        Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("other"));
        Assert.Single(CacheChecks(services));

        var rejected = new ServiceCollection();
        rejected.AddDistributedMemoryCache();
        Assert.Throws<KaleidoConfigurationException>(() => CreateBuilder(rejected, "localhost:6379").AddRedisCache("cache"));
        Assert.Empty(CacheChecks(rejected));
    }

    private static HealthCheckRegistration[] CacheChecks(IServiceCollection services)
    {
        if (!services.Any(x => x.ServiceType == typeof(IConfigureOptions<HealthCheckServiceOptions>)))
        {
            return [];
        }

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        return [.. provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(x => x.Name == "kaleido-redis-cache")];
    }

    [Fact]
    public void AddRedisCache_WithAnExistingDistributedCache_DoesNotReplaceIt()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        var builder = CreateBuilder(services, "localhost:6379");

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRedisCache("cache"));

        Assert.Equal(RedisErrorCodes.ConflictingCache, exception.Code);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDistributedCache));
    }
}

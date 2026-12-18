using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace Kaleido.Provider.Redis;

/// <summary>Explicitly selects Redis for the central Registry's derived HybridCache tier, not its authoritative store.</summary>
public static class RedisKaleidoServiceCollectionExtensions
{
    /// <summary>Registers a Redis-backed distributed cache for a central Registry authority.</summary>
    /// <remarks>
    /// Call after <c>AddCentralRegistry()</c> or <c>AddControlRegistry()</c> and choose the authoritative
    /// <c>IKaleidoRegistryStore</c> separately. With no call to this method, the Registry keeps its local
    /// HybridCache. This method never registers a Registry, Process or Eventing store and does not affect
    /// direct-target client catalogs. Connection options come from <c>ConnectionStrings:{connectionName}</c>.
    /// </remarks>
    /// <param name="builder">The Kaleido builder.</param>
    /// <param name="connectionName">The named Redis configuration under <c>ConnectionStrings</c>.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="KaleidoConfigurationException">The connection is missing or invalid, the host is not a central authority, or another distributed cache is already selected.</exception>
    public static IKaleidoBuilder AddRedisCache(this IKaleidoBuilder builder, string connectionName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        if (!builder.Services.Any(x => x.ServiceType == typeof(KaleidoRegistryOptions)))
        {
            throw new KaleidoConfigurationException(RedisErrorCodes.RequiresAuthority,
                "AddRedisCache() requires AddCentralRegistry() or AddControlRegistry() first.");
        }

        var connectionString = builder.Configuration[$"ConnectionStrings:{connectionName}"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new KaleidoConfigurationException(RedisErrorCodes.MissingConnectionString,
                $"ConnectionStrings:{connectionName} must name the Redis distributed cache.");
        }

        var parsed = TryParse(connectionString);
        if (parsed is null || parsed.EndPoints.Count == 0)
        {
            throw new KaleidoConfigurationException(RedisErrorCodes.InvalidConnectionString,
                "The Redis connection configuration must include an endpoint.");
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connectionString)));
        var selected = builder.Services.Select(x => x.ImplementationInstance).OfType<RedisCacheSelection>().FirstOrDefault();
        var registeredCache = builder.Services.LastOrDefault(x => x.ServiceType == typeof(IDistributedCache));
        if (selected is not null)
        {
            if (!string.Equals(selected.Fingerprint, fingerprint, StringComparison.Ordinal)
                || !ReferenceEquals(selected.CacheRegistration, registeredCache))
            {
                throw new KaleidoConfigurationException(RedisErrorCodes.ConflictingCache,
                    "This host already selected a different distributed cache.");
            }

            return builder;
        }

        if (registeredCache is not null)
        {
            throw new KaleidoConfigurationException(RedisErrorCodes.ConflictingCache,
                "This host already registered a distributed cache; Redis cannot silently replace it.");
        }

        builder.Services.AddStackExchangeRedisCache(options => options.ConfigurationOptions = parsed);
        builder.Services.AddSingleton(new RedisCacheSelection(fingerprint,
            builder.Services.Last(x => x.ServiceType == typeof(IDistributedCache))));
        builder.Services.AddHealthChecks().AddCheck<RedisCacheHealthCheck>(RedisCacheHealthCheck.Name,
            failureStatus: HealthStatus.Degraded, tags: ["kaleido", "provider", "cache"], timeout: TimeSpan.FromSeconds(2));
        return builder;
    }

    private static ConfigurationOptions? TryParse(string configuration)
    {
        try
        {
            return ConfigurationOptions.Parse(configuration, ignoreUnknown: false);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

internal sealed record RedisCacheSelection(string Fingerprint, ServiceDescriptor CacheRegistration);

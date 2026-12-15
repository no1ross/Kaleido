namespace Kaleido.Provider.Redis;

/// <summary>Error codes for explicit Redis-backed Registry cache registration.</summary>
public static class RedisErrorCodes
{
    /// <summary>The named Redis connection string was not configured.</summary>
    public const string MissingConnectionString = "redis_missing_connection_string";

    /// <summary>The Redis configuration cannot be parsed or has no endpoint.</summary>
    public const string InvalidConnectionString = "redis_invalid_connection_string";

    /// <summary>Only a central Registry authority can select the optional Redis cache.</summary>
    public const string RequiresAuthority = "redis_requires_authority";

    /// <summary>A different distributed cache has already been selected for this host.</summary>
    public const string ConflictingCache = "redis_conflicting_cache";
}

# Kaleido.Provider.Redis

`Kaleido.Provider.Redis` is an **optional distributed cache** for the central Registry's derived HybridCache views. It is not an `IKaleidoRegistryStore`: SQLite, MongoDB or a host-owned durable store still holds authoritative registrations, instance leases, current-version pointers and build capabilities. It never registers a Process store, outbox, HTTP listener, central participant or direct-target client catalog.

## Registration

An authority host chooses its durable store and then opts in to Redis explicitly:

```csharp
builder.Services.AddKaleido(builder.Configuration, new()
{
    ServiceName = "registry",
    ServiceVersion = "1",
    Assemblies = [typeof(Program).Assembly],
})
    .AddCentralRegistry(registryOptions)
    .AddMongoRegistryProvider(registryUri, "registry_data")
    .AddRedisCache("redis");
```

Configure `ConnectionStrings:redis` with the host's **secret-backed StackExchange.Redis configuration** (for example, an endpoint and a short connection timeout); do not check passwords into appsettings or log the connection string. `AddRedisCache` validates a nonempty named connection with at least one endpoint, requires an already selected central Registry role, and fails if a different `IDistributedCache` was registered. Repeating it with the exact same connection configuration is harmless; a different string fails closed rather than silently switching credentials or endpoints. It registers only Microsoft's Redis-backed `IDistributedCache`; the Registry's existing `AddHybridCache()` adopts that optional second tier. Omit the call for local HybridCache only. Registration parses options without contacting Redis, so an unavailable cache does not prevent the authority from starting against its durable store. Explicit selection registers one bounded read-only `kaleido-redis-cache` check without a `ready` tag; cache loss degrades that optional dependency, not the authoritative Registry store.

## Multi-node cache behavior

Nodes that share Redis must also share **the same authoritative store** and `Kaleido:Registry:Authority:Cache:KeyPrefix`. Use a distinct, simple prefix (letters, digits, colon and hyphen) for each environment or authority with a different catalog; Redis contains unfiltered, derived Registry views and immutable build documents, so protect it with access controls and transport encryption. A caller-filtered Registry response and its ETag are computed per request after reading the shared view, never written to Redis. Direct-target clients validate their app-only, version-pinned local Registry document at startup; they do not use this Redis tier.

`ViewTtl` bounds shared merged-view staleness (default one second), while immutable build capabilities have their own `CapabilitiesTtl` (default one year). `ViewLocalTtl` and `CapabilitiesLocalTtl` may shorten each node's first-tier lifetime. Writes invalidate the writer's view and advance its **node-local** generation; other nodes may keep a previous generation until `ViewTtl`, so this is not synchronous cross-node invalidation. Registry housekeeping and current-version selection always use the authoritative store. Redis eviction, restart or unavailability removes only derived entries: a miss builds from the store, and an unavailable Redis second tier does not erase registrations or turn an unverified target into a destination. For generation-ordering work separate from this package, see #645.

The [real Redis functional tests](../../../tests/Providers/Kaleido.Provider.Redis.FunctionalTests/RedisRegistryCacheFunctionalTests.cs) run disposable Testcontainers Redis 7.4.7 (digest pinned) under Podman locally or CI's container runtime, alongside two TestServer authority nodes and a durable SQLite authority store. They cover cross-node sharing, expiration/eviction, distinct prefixes, caller-filtered ETags, a Redis outage and restart, and store-backed recovery. See [central Registry cache](../../Capabilities/Registry/Kaleido.Registry.Server/README.md#cache-kaleidoregistryauthoritycache) and the [deployment guide](../../../docs/guide/deployment.md).

# Kaleido.Provider.MongoDB

This explicit, durable MongoDB provider implements Kaleido's Process context and transaction, Eventing outbox, Process.Server idempotency and control Registry store contracts. It supports multiple service/Registry hosts against a **MongoDB replica set**; transactions on a standalone `mongod` are not supported. Registry watch updates require MongoDB 4.2+ pipeline updates, and the functional suite pins a supported MongoDB 8.0.38 image; deploy on a vendor-supported server version. `Kaleido.Provider` supplies the neutral store-contract dependencies, and Registry.Server supplies the authoritative `IKaleidoRegistryStore` contract. Redis, if separately installed, caches *derived* Registry views and never substitutes for this store.

## Registration

Provide a MongoDB URI through the host's secret-backed `ConnectionStrings:orders` configuration, and select a service database explicitly:

```csharp
builder.Services.AddKaleido(builder.Configuration, new()
{
    ServiceName = "orders",
    ServiceVersion = "1",
    Assemblies = [typeof(Program).Assembly],
})
    .AddCapabilities()
    .AddMongoProviders("orders", "orders_data");
```

The aggregate selects `IProcessContextStore`, `IKaleidoOutboxStore`, `IProcessIdempotencyStore` and `IProcessTransactions` over **one database and one scoped transaction session**. Individual `AddMongoContextProvider(uri, databaseName)`, `AddMongoOutboxProvider(uri, databaseName)` and `AddMongoIdempotencyProvider(uri, databaseName)` calls choose only the requested store. Do not mix a different provider choice for the same store. A consumer-owned outbox on this database can join `IMongoKaleidoTransaction.Current`; an outbox on another database is not atomic with Process state. The MongoDB driver URI is never emitted in an error message or logged by the provider. Choosing any of these three stores auto-registers one bounded service-database readiness check, not one check per store interface.

A dedicated authority host instead calls `AddMongoRegistryProvider(uri, "registry_data")` with its **own database**, separate from service stores. Only that call registers the authoritative control Registry store; it is not part of `AddMongoProviders` and does not select an HTTP listener, participation, authentication or a cache. The host must configure the appropriate Registry reader/registrant authorization and a TLS-protected replica set. The distinct authority database registers its own bounded `kaleido-registry-store` readiness check. A missing named URI or invalid database name fails registration with a MongoDB-specific error code; source credentials belong in the host's secret provider, not in a checked-in settings file.

## Stored behavior and indexes

- Process state is keyed by `(processor, version, processId)`, saved conditionally on its version and returned with the version incremented. Current steps, ordered available steps, pending information, caller tags and the exact target service/version of a hand-off survive a restart. A stale save raises `ProcessConcurrencyException`.
- A Process transition opens one replica-set session. The Process state and its outbox events join that session; even an in-transaction state read sees its pending save. It commits state and events together and rolls both back when disposed without a commit. The provider initializes outbox indexes before opening a transaction so collection/index creation cannot conflict with its commit. A commit with an `UnknownTransactionCommitResult` retries **the commit only** once, never the Process handler; if the result is still unknown, the exception is surfaced for reconciliation, not treated as proof that nothing was saved. Side effects outside the database are not made atomic automatically.
- Outbox claims are atomic per event, leased to the claiming instance and fenced by owner and unexpired lease for completion/failure. Retry, park and relay-health records carry the writer's service and version. The provider creates due-event and relay-heartbeat indexes once per host. Multiple service versions may share one database; one relay drains that database's due events.
- Idempotency admission uses a conditional key update and an admission-id fence, retaining opaque replay bytes until expiry. The provider creates its TTL index once per host on first admission; correctness uses the explicit expiry value, not MongoDB's eventual TTL cleanup. An abandoned lease does not automatically free an unexpired key.
- Registry build registrations, instances, watch and current-version pointers survive an authority restart. Service names compare without case while build and route versions remain exact. A sweep hides builds with no instances but retains their capability payload as an inactive tombstone so a late instance can reactivate it without losing definitions. Authority housekeeping removes the inactive capability payload after the configured `Retention`, comparing exact UTC ticks; there is **no independent Mongo TTL deletion** that can race a live instance. It first preserves a small retired-build identity marker, so a service returning *after* that grace is refused (or its heartbeat reports Unknown) until it registers its full build again. Reactivation before expiry clears the timeout, and retired markers remain as small identity records rather than capability payloads. The provider creates heartbeat, live-build and inactive-expiry indexes once per authority. A malformed stored record or V1 contract fails closed; authorization remains in Registry.Server/Hosting.

Collection/index changes are not a silent migration policy. Plan upgrades for existing data deliberately; the provider never truncates a deployment database. The [replica-set functional tests](../../../tests/Providers/Kaleido.Provider.MongoDB.FunctionalTests/MongoProviderHostFunctionalTests.cs) use Testcontainers with a pinned MongoDB image under Podman locally or the CI container runtime, and the [Registry conformance suite](../../../tests/Providers/Kaleido.Provider.MongoDB.FunctionalTests/MongoRegistryStoreConformanceTests.cs) runs the same atomic store contract as SQLite. See [provider dependencies](../../../docs/architecture/dependencies.md) and the [persistence guide](../../../docs/guide/persistence.md).

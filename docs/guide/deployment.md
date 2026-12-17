# Deployment

Running a Kaleido service for real: several instances, the database schema, health, and what to
watch. The wiring examples are compiled (`docs/guide/examples/Deployment`). Deploy a supported
.NET 10 runtime (and ASP.NET Core runtime for web hosts); earlier .NET 8/9 hosts must be upgraded
before consuming `net10.0` Kaleido packages. Check the host's authentication and EF Core query
behavior when moving its dependencies to the .NET 10 line.

## Several instances

The generic Process runtime now owns `IProcessContextStore`/`IProcessTransactions` and Process.Server owns neutral `IProcessIdempotencyStore` replay (format plus opaque bytes). `AddProcess()` selects neither an in-memory context store nor an idempotency store; [`Kaleido.Provider.InMemory`](../../src/Providers/Kaleido.Provider.InMemory/README.md)'s `AddInMemoryProviders()` is an explicit development choice, never a multi-instance store. The HTTP and SQLite adapters now use neutral Process.Server admission/replay (#618/#623), but old HTTP-shaped SQLite rows are not migrated automatically; the examples below describe deployment requirements, not a promise of backward-compatible data conversion.

Kaleido keeps no state in the instance once the stores are durable, so instances can be added and
removed freely. They share the database:

```mermaid
flowchart LR
    lb["Load balancer"]
    i1["Instance 1<br/>requests + relay"]
    i2["Instance 2<br/>requests + relay"]
    db[("Shared database<br/>process state, outbox, idempotency")]
    pub["Your broker / publisher"]

    lb --> i1
    lb --> i2
    i1 <--> db
    i2 <--> db
    i1 -- "events (claimed with a lease)" --> pub
    i2 -- "events (claimed with a lease)" --> pub
```

For the default no-central setup, deploy each version's service behind its own stable BaseUrl origin (a load balancer can serve a pool). Each service maps local `GET /registry`, `/processes/...` and `/queryable/...` on its own origin; the Registry lists only that service's version and its published relative bindings, and remains available without central participation. A purpose-built orchestration/API backend explicitly configures `(ServiceName, ServiceVersion, BaseUrl origin)` for every known target, reads each local Registry with service credentials, and executes the published paths as the actual caller. Keep an older version's origin reachable while its processes or pinned hand-offs need it. The backend owns its target configuration and routing; Kaleido does not ship a generic browser UI; the optional combined Registry/YARP host is installed separately from direct service hosts.

For host-specific strict JSON examples and all supported key paths, see the [host profiles](README.md#configuration-and-host-profiles) and [configuration reference](../CONFIGURATION.md). For central deployments, configure `Kaleido:Client:BaseUrl` and service credentials for central registration/read. `AddHosting()` participates when it publishes callable capabilities, and `AddClients()` hydrates the central Registry for outbound calls; individually registered hosts can still call `AddRegistryHttpParticipation()` explicitly. The optional central authority publishes logical routes and status across services, never instance addresses; it does not replace any local Registry. Central-mode clients do not silently fall back to local discovery during an outage ([ADR 0053](../decisions/0053-versioned-local-registry-and-optional-central-participation.md)). The current preview MCP reader uses this optional central setup. To combine the authority and router, install `Kaleido.Registry.Router` only on the dedicated authority host, choose its store explicitly and configure its trusted `Kaleido:Registry:Router:Targets` list of service/version/VIP origins. The combined host maps central `/registry` and YARP's approved Process/Queryable paths; `AuthorizationMode.None` remains Development-only for the authority. It reloads VIP approvals live, drops removed destinations immediately, keeps approved routes while a service reports Unavailable and converges to Registry changes within the HybridCache view TTL plus router refresh interval on each node. Distribute config to every node, use HTTPS for non-local destinations carrying caller credentials, and validate the target API's caller token at the destination; Redis is not a route-update bus. See the [optional router](../../src/Capabilities/Registry/Kaleido.Registry.Router/README.md) and [ADR 0065](../decisions/0065-optional-combined-registry-router.md).

Kaleido maps its capability and Registry endpoints over ordinary ASP.NET Core HTTP. The host configures its HTTP listener, TLS termination and any gateway; Kaleido does not create listeners or choose a provider. Pin a Process continuation to its published service version, use a fresh idempotency key for a new write, and share a durable idempotency store across instances. A managed router may use configured service/version-to-VIP mappings, but no instance address or VIP enters Registry V1.

A central Registry authority using `AuthorizationMode.None` maps only in Development; other environments fail at startup with `invalid_options`. In production the host must configure app-only registrant and reader policies, validate each token's audience against the Registry API, use TLS (and mTLS where needed), and rotate short-lived service credentials. Kaleido does not install authentication middleware, choose an identity provider or manage the listener's certificates. Direct service-to-service hosts are not subject to this central-authority-only guard.

| Concern | How it stays correct |
| --- | --- |
| Two calls for one process on two instances | the state is saved conditionally on its version: the second gets **409** `pro_process_conflict` and can retry on the new state |
| A retried call on another instance | the idempotency record is in the shared store, so the retry is answered from it |
| Every instance runs the event relay | events are **claimed with a lease**: one instance publishes each; a crashed instance's claims expire and are taken over (at least once) |
| In-memory stores | each instance sees only its own processes and events: **not** for several instances |
| An MCP form (a guided lookup, an answers or confirmation form) or an `answersToken` answered on another instance | the state is protected with ASP.NET Data Protection: the instances must share one key ring ([below](#mcp-on-several-instances-one-key-ring)), or the form is refused and the user searches again |
| Local Registry on several service instances | each instance serves its own service version's catalog; no central store, registration or heartbeat is needed |
| Optional central Registry on several nodes | the durable authority store is authoritative; each node's HybridCache keeps short-lived merged views and immutable build capabilities. Explicit [`AddRedisCache("redis")`](../../src/Providers/Kaleido.Provider.Redis/README.md) on the central authority shares only derived views through Redis `IDistributedCache`; with no Redis, eviction or an outage, reads rebuild from the store. Choose one `KeyPrefix` per authority/environment and keep direct-target client catalogs local ([registry cache](../../src/Capabilities/Registry/Kaleido.Registry.Server/README.md#cache-kaleidoregistryauthoritycache)) |

### MCP on several instances: one key ring

When the MCP adapter asks the user to search for a record and pick it (a guided lookup with forms),
the search results travel to the client and back between the forms, encrypted and signed with ASP.NET
Data Protection; so do the state of every answers or confirmation form and the `answersToken` (#516) ([MCP README](../../src/Mcp/Mcp/README.md#lookups)). The answer to a form can
reach another instance than the one that showed it, so every instance needs the same keys - the same
**application name** and the same **key storage**:

<!-- snippet: deployment-key-ring -->
```csharp
// Every instance: the same application name and the same key storage. A folder every instance
// mounts works as is; packages store the keys in Redis, Azure Blob Storage or a database
// (PersistKeysToStackExchangeRedis, PersistKeysToAzureBlobStorage, PersistKeysToDbContext).
services.AddDataProtection()
    .SetApplicationName("orders")
    .PersistKeysToFileSystem(sharedKeys);
```

- Protect the stored keys at rest as your platform recommends (`ProtectKeysWithCertificate`,
  `ProtectKeysWithAzureKeyVault`...); they are the host's, not Kaleido's.
- A single instance needs nothing, and neither does Azure App Service, which shares its default key
  location between the instances of an app.
- **How you know it is wrong:** outside Development, a host that configured no key storage logs a
  Warning at startup ("no Data Protection key storage is configured"). When a form is answered on an
  instance that lacks its key, that instance logs a Warning ("the MCP instances ... do not share one
  key ring"), counts it in `kaleido.mcp.states_refused` with reason `unknown_key` and the state's kind,
  and tells the user to start again. Nothing runs.

## The database schema

Kaleido never creates or migrates your schema. With your own stores it is yours (migrations as usual).
The [SQLite reference provider](../../src/Providers/Kaleido.Provider.SQLite/README.md) creates a **new** schema through an explicit host `EnsureCreatedAsync()` call and implements opaque Process.Server replay on that schema. It does not migrate old HTTP-shaped replay columns or Registry registration keys: plan a deliberate migration before reusing an existing database (#587/#623).

## Health

| Check | Registered by |
| --- | --- |
| The outbox (`kaleido-outbox`): a relay was seen draining it within `Kaleido:Events:RelaySeenWithin`, and no backlog (oldest due event within `BacklogMaxAge`, at most `BacklogMaxCount` due); `Degraded` otherwise (`OutboxHealthFailureStatus`) | `AddKaleido()`, every service ([Events and the outbox](events-and-outbox.md#is-a-relay-running)) |
| Initial registration and central read (`kaleido-registration`), optional | BaseUrl-selected `AddHosting()` publishers or `AddClients()` readers, and explicit `AddRegistryHttpParticipation()` hosts; readers never publish an empty service ([participant README](../../src/Capabilities/Registry/Kaleido.Registry.Client/README.md)) |
| Central Registry store (`kaleido-registry-store`) and expected versions (`kaleido-registry-completeness`), optional | `AddControlRegistry()` on the separate authority host only |
| Your database | you (the SQLite provider registers none) |

<!-- snippet: deployment-health -->
```csharp
// BaseUrl-selected participation adds kaleido-registration; no client probes another service.
// Your database is yours to check.
services.AddHealthChecks()
    .AddDbContextCheck<OrdersDbContext>("orders-database");
```

<!-- snippet: deployment-health-map -->
```csharp
app.MapHealthChecks("/health");
```

There are no downstream client health probes. In the direct-target setup, the backend handles target availability and failures; no central heartbeat determines readiness. In optional central mode, the authority's service-version heartbeat supplies availability, and an outage after a participant's first read does not pull that host out of readiness.

## What to monitor

Kaleido instruments with .NET `ActivitySource` and `Meter`. `AddOpenTelemetry()`
([`Kaleido.Observability.OpenTelemetry`](../../src/Observability/Observability.OpenTelemetry/README.md))
exports them; any other listener works too.

<!-- snippet: deployment-telemetry -->
```csharp
kaleido.AddOpenTelemetry();   // export target under Kaleido:OpenTelemetry in configuration
```

| Meter | Watch |
| --- | --- |
| `Kaleido.Processor` | `kaleido.processor.execution_failures`, `kaleido.processor.step_failures`, `kaleido.processor.execution.duration` |
| `Kaleido.Queryable` | `kaleido.queryable.execution_failures`, `kaleido.queryable.execution.duration` |
| `Kaleido.Events` | `kaleido.events.failed` (publishing retries), `kaleido.events.parked` (gave up: needs a person), `kaleido.events.enqueue_failures` (events lost) |
| `Kaleido.Mcp` | `kaleido.mcp.tool_calls` by outcome (`completed`, `input_required`, `refused` - the caller's request was refused, not an error span - `error`, `canceled`) and `kaleido.error.code` (one of the adapter's tool-call codes), `kaleido.mcp.tool_call.duration`, `kaleido.mcp.states_refused` by kind and reason (`unknown_key`: the instances do not share a key ring) |

Logs follow one rule: Information is a few lines per request; caller errors (400, 401, 403, 409) are
Warnings, logged once; Errors are failures of the service. Every log, span and event carries the
request id and process id ([Callers and correlation](callers-and-correlation.md)).

## Before production

- Durable stores for state, outbox and idempotency ([Persistence](persistence.md)).
- A relay for every outbox database: `AddOutboxRelay<TPublisher>()` with your `IEventPublisher`, on one of the services or a host with nothing else ([Events and the outbox](events-and-outbox.md)).
- Authentication, and `Authenticated` or `ZeroTrust` ([Callers and correlation](callers-and-correlation.md)).
- An event redaction policy for classified fields.
- Alerts on parked events and enqueue failures.
- With the MCP adapter on several instances, one Data Protection key ring for all of them
  ([above](#mcp-on-several-instances-one-key-ring)).

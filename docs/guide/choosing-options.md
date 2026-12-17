# Choosing options

Every registration on the Kaleido builder (`services.AddKaleido(...)`), when to use it, and where it is
explained. See the [configuration reference](../CONFIGURATION.md) for all owner-scoped keys and the [host profiles](README.md#configuration-and-host-profiles). One choice per row group; the startup checks reject combinations that contradict each
other.

## Transport

| I want to | Register | See |
| --- | --- | --- |
| Publish a Process/Queryable service over HTTP, no central authority | `AddHosting()` + explicit stores, then `MapKaleido()`; local `GET /registry` and capability routes stay on this service's origin | [Getting started](getting-started.md#4-publish-it-over-http) |
| Let a trusted backend read the full local catalog | Configure `Kaleido:Registry:LocalReaderPolicy` as a host ASP.NET policy for app-only service credentials; user reads remain caller-filtered | [Local Registry listener](../../src/Capabilities/Registry/Kaleido.Registry.Hosting/README.md) |
| Call known remote service versions directly (default) | `AddClients()` without central participation; configure each `(ServiceName, ServiceVersion, BaseUrl origin)` target in your purpose-built backend, read its own Registry with service credentials, then invoke published relative paths as the actual caller. Pin Process versions and hand-offs; direct mode needs neither the optional combined YARP host nor a generic browser UI | [Deployment](deployment.md#several-instances) |
| Opt into central Registry reads/registration over HTTP | Configure gateway `Kaleido:Client:BaseUrl` and credentials: `AddHosting()` publishes callable capabilities, while `AddClients()` hydrates outbound clients; local Registry still exists | [Registry HTTP client](../../src/Capabilities/Registry/Kaleido.Registry.Client/README.md) |
| Call by central current version (optional) | `AddClients()` with `Kaleido:Client:BaseUrl`; start the host to hydrate the central Registry; never fall back to direct reads on an outage | [Queryable HTTP client](../../src/Capabilities/Queryable/Kaleido.Queryable.Client/README.md) |
| Publish to AI agents (optional current preview) | `AddHttp()` + BaseUrl-selected `AddClients()` + `AddMcp()` with token exchange; the reader-only MCP host currently needs central discovery but does not register an empty service | [MCP README](../../src/Mcp/Mcp/README.md) |
| Publish several services to agents in one place (optional) | One reader-only MCP host: caller-filtered central Registry discovery supplies tools, while hydrated metadata and Process results drive pinned continuations | [MCP guide](getting-started.md#6-publish-it-to-ai-agents-mcp) |

## Optional central registry

No central authority is needed for direct HTTP services or known-target clients. The following are real OSS preview options, explicitly installed only for deployments that need a shared central view (including the current MCP reader); central packages have not been extracted.

| I want to | Register or configure | See |
| --- | --- | --- |
| Host the control registry over HTTP with an external router | `AddCentralRegistry(options)` + explicit `AddRegistryStore<T>()` + `MapKaleido()` | [HTTP hosting](../../src/Composed/Hosts/Kaleido.Hosting.AspNet/README.md) |
| Host the combined control Registry/YARP router | Install `Kaleido.Registry.Router`; call `AddCentralRegistryRouter(routerOptions?)` + explicit authority store + `MapKaleidoRegistryRouter()` with approved `Kaleido:Registry:Router:Targets` | [Router](../../src/Capabilities/Registry/Kaleido.Registry.Router/README.md) |
| Share cached views across registry nodes | register `IDistributedCache` on the registry host; tune `Kaleido:Registry:Authority:Cache` | [Registry cache](../../src/Capabilities/Registry/Kaleido.Registry.Server/README.md#cache-kaleidoregistryauthoritycache) |
| Participate as a service or Registry reader | Configure `Kaleido:Client:BaseUrl` with `AddHosting()` for publishers or `AddClients()` for readers; explicit `AddRegistryHttpParticipation()` remains available | [Participant README](../../src/Capabilities/Registry/Kaleido.Registry.Client/README.md) |

## Process state

| Situation | Register | See |
| --- | --- | --- |
| Tests, local evaluation | [`AddInMemoryProviders()`](../../src/Providers/Kaleido.Provider.InMemory/README.md) or one `AddInMemory*Provider()` explicitly (lost on restart) | [Persistence](persistence.md) |
| Samples, local development, a reference | `AddSqliteContextProvider(connectionString)` | [SQLite README](../../src/Providers/Kaleido.Provider.SQLite/README.md) |
| Production | `AddContextStore<T>()` on your database | [Persistence](persistence.md#your-own-stores-on-ef-core) |

## Events

| Situation | Register | Guarantee |
| --- | --- | --- |
| Every service | `AddOutboxStore<T>()` (or `AddSqliteOutboxProvider`), on the context store's database | its events are written with its state |
| The host that publishes (one per outbox database: a service, or a host with nothing else) | `AddOutboxRelay<TPublisher>()` | at least once, retried, parked after the last attempt |
| You run your own bus or dispatcher | your `IEventPublisher`, on the relay host | the relay's, then your bus's |
| State and event atomic | `AddTransactions<T>()`, with the store and the outbox on the same database | both or neither |

See [Events and the outbox](events-and-outbox.md).

## Retries and idempotency

| Situation | Register |
| --- | --- |
| One instance, tests | `AddInMemoryProviders()` or explicitly select `AddInMemoryIdempotencyProvider()` for that store alone |
| Several instances, or retries across restarts | `AddIdempotencyStore<T>()` (or `AddSqliteIdempotencyProvider`) |

See [Processes - Concurrent and repeated calls](processes.md#concurrent-and-repeated-calls).

## Callers

| Situation | Set or register | See |
| --- | --- | --- |
| Local evaluation | `AuthorizationMode = None` | [Callers](callers-and-correlation.md#authentication-is-the-hosts-authorization-is-declared) |
| Signed-in callers, rules where needed | `Authenticated` (default) | [AUTHORIZATION](../architecture/authorization.md) |
| Nothing published without a rule | `ZeroTrust` | [AUTHORIZATION](../architecture/authorization.md) |
| Calls to other services carry the user's token | nothing (`Kaleido:Client:OnBehalfOfCalls = Forward`, the default) | [Callers](callers-and-correlation.md#which-token-a-service-sends) |
| Exchange the user's token (required on an MCP host) | `Kaleido:Client:OnBehalfOfCalls = Exchange` + `AddKaleidoClientHandler<T>()` | [Callers](callers-and-correlation.md#which-token-a-service-sends) |
| The service's own calls carry its app token | `AddKaleidoClientHandler<T>()` (client credentials, any library) | [Client README](../../src/Transports/Kaleido.Transport.Client/README.md) |

## Redaction and observability

| Situation | Register | See |
| --- | --- | --- |
| Classified fields in events | `AddEventRedaction(...)` or `AddEventRedactor<T>()` | [Events - Redaction](events-and-outbox.md#redaction) |
| Export traces and metrics | `AddOpenTelemetry()` | [OpenTelemetry README](../../src/Observability/Observability.OpenTelemetry/README.md) |

## Queries on EF Core

| Situation | Register | See |
| --- | --- | --- |
| Count full pages in the database | the EF Core `IQueryContextExecutor<>` | [Queries](queries.md#counting-and-listing-on-your-database) |

# Changelog

All notable changes to the Kaleido packages. The packages share one version
([`docs/VERSIONING.md`](docs/VERSIONING.md)); during the preview any release may contain breaking
changes, each named in its pull request. The format follows [Keep a Changelog](https://keepachangelog.com/);
from 1.0 the versions follow [Semantic Versioning](https://semver.org).

## [Unreleased] - 1.0.0 previews

The preview builds (`1.0.0-preview.{height}`): published to the repository's GitHub Packages feed,
and tagged previews also to nuget.org.
The changes below are grouped by area; the pull requests carry the details and their breaking-change
sections.

### Breaking changes
- **Opt-in terminal Process state retention** (#555, [ADR 0069](docs/decisions/0069-opt-in-process-state-retention.md)): `IProcessContextStore` now requires bounded `PurgeEndedAsync(ProcessStoreScope, cutoff, maxCount, cancellationToken)`; update every consumer-written context store (even if its host does not opt into cleanup). `AddProcessPurge()` alone installs one Process-owned scheduled worker; plain `AddProcess()` never deletes data. The configurable 90-day cutoff uses stored `UpdatedUtc` and exact service/version scope, with an explicit allowlist for retired versions. Only `Complete` and `BusinessFailure` may be purged; handed-off origins, active/awaiting state, event outbox and idempotency records remain. In-memory, SQLite and MongoDB stores implement the native bounded operation. New MongoDB saves carry indexed purge metadata; pre-feature documents without it are not backfilled or automatically purged. The compiled consumer persistence recipe adds state/time columns: migrate its host-owned schema deliberately before reusing an existing file. A purged state read is 404; no built-in admin endpoint is introduced.
- **Secured HTTP, caller-chain audit and always-on health** (#574, [ADR 0068](docs/decisions/0068-tls-caller-chain-and-always-on-health.md)): `Kaleido:Http:Transport` now requires HTTPS on effective listeners and approved outbound/router origins in every environment, including Development and loopback; a platform securing an HTTP hop must explicitly choose `SecuredByPlatform`. Mapping local capability endpoints with `AuthorizationMode.None` outside Development fails instead of warning. The token's entry application is read from `azp` or nearest `act`, not provider-specific `appid`; a bounded, trusted-network-only `X-Kaleido-Caller-Chain` is appended per hop and recorded in correlation/events/tracing as an informational audit hint, never an authorization input. Selected HTTP roles automatically map anonymous configurable `/health/live` (no checks) and `/health/ready` (only `ready` checks) without an off switch; remove any host mapping of those same paths. The earlier #574 credential API removal and canonical `Kaleido:Client:OnBehalfOfCalls` remain in force. Registry V1 and event discriminators are unchanged; the separate PriorAuth sample adoption is not a framework PR prerequisite.
- **Shared transport contracts and client/host infrastructure** (#661, [ADR 0063](docs/decisions/0063-transport-contracts-and-client-host-infrastructure.md)): retire the six standalone `.Http` projects and the separate `Kaleido.DirectTargets` package. Data-only HTTP/JSON request shapes, headers, errors and fixed paths now ship in ASP.NET-free `Kaleido.Transport.Contracts`; generic direct-target validation and outbound credential/resilience handling live in `Kaleido.Transport.Client`; generic inbound filters live in `Kaleido.Transport.AspNet`. Process/Queryable hosting packages contribute only installed Registry bindings, while `Kaleido.Queryable.Client` owns CLR-to-JSON conversion. Update preview package references and public namespaces together; method/path values, caller security boundaries, explicit role/store selection and Registry V1 data remain unchanged. The earlier #659 entry below records the preceding preview checkpoint, whose `.Http` package layout this entry supersedes.
- **HTTP-only Registry, clients and ASP.NET hosting** (#659, [ADR 0062](docs/decisions/0062-http-only-registry-and-aspnet-composition.md)): forward-remove Kaleido-owned gRPC/proto, mixed-direct registration and per-target transport selectors. Registry V1 no longer has `routing[]` or transport fields; installed callable bindings contain only `{ operation, method, path }`, with origins still taken from trusted configuration. `Kaleido.Process.Client`, `Kaleido.Queryable.Client` and `Kaleido.Registry.Client` now contain their HTTP implementations; `Kaleido.Clients.AddClients(options?)` bundles them. Process, Queryable and both local/authority Registry ASP.NET adapters live in `Kaleido.*.Hosting`; `Kaleido.Hosting.AspNet.AddHosting(options?)` selects the capability-service role and `Kaleido.Registry.Hosting.AddCentralRegistry(registryOptions?, serverOptions?, httpOptions?)` selects only the authority role. `MapKaleido()` maps the selected role without installing a store, a listener, central participation or the other role. Direct clients verify exact target identity and safe paths through app-only startup reads; they retain the verified catalog and fail startup on an unverified target. `IncludeFrameworkMessages` moves from HTTP replay options to `KaleidoProcessOptions` and affects external replies only; neutral runtime results stay unfiltered. Kaleido-configured OTLP uses HTTP/protobuf only (default collector port 4318), rejecting gRPC protocol overrides. The separate PriorAuth sample worktree is not migrated here; subsequent bullets record earlier preview states superseded by this change.
- **Registry V1 replaces the preview Registry wire and runtime rules** (#647, [ADR 0057](docs/decisions/0057-versioned-registry-contract-and-public-package-boundary.md), [ADR 0058](docs/decisions/0058-separate-local-registry-http-from-central-authority-listener.md)): `Kaleido.Contracts.Registry.V1.RegistryDocument` and its versioned control/status/availability messages are the only Registry contracts; the removed KaleidoRegistry, ProcessRegistryItem, QueryableRegistryItem, binding and constraint DTOs have no aliases or adapter path. Rebuild any custom publisher, client, store or UI against the grouped `Services`, logical `Routing`, `Snapshot` and `Diagnostics` shapes; check `Contract.Name = kaleido-registry` and `Contract.Version = 1.0` independently of a service version, deployed build or revision. First-party GETs pin V1 with `X-Kaleido-Registry-Contract-Version`; an unsupported pin returns a V1 error and HTTP 406. Process and Queryable project one effective V1 definition at startup and use its typed input, access, step, field and paging rules at runtime; DataAnnotations are authoring inputs, not hidden execution checks. Installed HTTP adapters overlay only their own V1 operation bindings. `GET /registry` remains service-local; use `AddHttpHosting()`/`MapKaleido()` and explicit `Kaleido:Targets` with `AddHttpClients()` for peer-to-peer calls without an authority. The SDK's one Registry client retains both direct and opt-in central modes with the same credential/resilience pipeline. The central HTTP listener now lives in `Kaleido.Registry.Control.Http.Server`, separate from the local listener, while its authority remains in this repository pending extraction. SQLite retains existing registration rows but rejects old preview JSON on read with `sqlite_invalid_stored_record`; migrate old data explicitly rather than silently reinterpreting it. Process/Queryable request and state contracts do not acquire a Registry V1 version.
- **Router-free service-local HTTP and direct targets** (#641, #643, #644, [ADR 0056](docs/decisions/0056-service-local-registry-and-direct-targets.md)): service hosts now map `GET /registry`, `/processes/...` and `/queryable/...` without a `/{service}/{version}` prefix. Name/version remain service identity, durable Process state and pinned hand-offs, not URL components. The local Registry publishes safe relative bindings. A .NET consumer can configure explicit `(ServiceName, ServiceVersion, BaseUrl origin)` entries under `Kaleido:Targets` and use `AddHttpClients()` without central participation; host-wide app-only catalog/ETag caching and bounded background warmup recover when a known target starts later without gating host readiness. An unconfigured, wrong-version, unreachable or unsafe target fails safely before an unapproved credential-bearing call; all named Kaleido clients now refuse automatic redirects. A sole configured direct version permits `GetClient(service)`; multiple versions require a pin. Cross-service `[Lookup]` and published field lookup metadata now name `ServiceName` and required `ServiceVersion` (rather than the prior `Service` field); their default `Group` is a non-URL key including the target version. The actual consuming API/agent/UI, not the Process publisher, resolves and calls the lookup. Explicit `AddRegistryHttpParticipation()` remains a real OSS central-client option, with a shared gateway selecting the service/version from separate routing headers and forwarding the same unprefixed published path; no router host is shipped here. The central authority is still in this repository until separate #642 extraction, but its neutral `Registry.Server` delegates HTTP path/default-route validation to the HTTP adapter and rejects unvalidated transport declarations. Update local URL assumptions, target configuration, lookup attributes and gateway routing together; old previews' versioned local routes do not remain mapped. A generic browser UI and managed aggregate are separate work.
- **.NET 10 minimum** (#579, [ADR 0055](docs/decisions/0055-net10-only-runtime-target.md)): runtime packages now target `net10.0` only, with ASP.NET Core/EF Core/SQLite 10.x and OpenTelemetry 1.21 dependencies; the analyzer-only package still targets `netstandard2.0`. Retarget and deploy existing .NET 8/9 hosts on a supported .NET 10 runtime before upgrading the exact-version Kaleido package set, and validate hosting and EF query behavior. The repository builds with the .NET 10 SDK and C# 14. MCP moves to the latest working 2.3.x patch (2.3.1); 2.4.0 tool-result serialization is blocked by the upstream fix for modelcontextprotocol/csharp-sdk#2012, which has not shipped in a stable package.
- **Optional central Registry and composed entry points** (#632, #633, [ADR 0053](docs/decisions/0053-versioned-local-registry-and-optional-central-participation.md), [ADR 0054](docs/decisions/0054-composed-client-and-http-host-entry-points.md)): each composed HTTP service exposes a caller-filtered `/{service}/{version}/registry` with only its local capability/binding catalog, whether or not it explicitly registers with the central authority. `Kaleido.Hosting.AddHosting()` is renamed `AddCapabilities()`; `AddHttpHosting()` registers capability/HTTP/local-read services in one call, with `MapKaleido()` mapping their local routes, while `AddCentralRegistryHttpHosting()` retains a separate authority role and explicit store. `Kaleido.Clients` bundles neutral outbound contracts; `Kaleido.Clients.Http.AddHttpClients()` installs Process, Queryable and Registry HTTP clients without starting central participation. Local-only outbound clients must name the target version; they read only its versioned local Registry, revalidate an ETag and reject missing/unsafe routes. Explicit `AddRegistryHttpParticipation()` keeps the existing full hydrated central discovery and current-version selection without an outage fallback. A target's app-only local reader policy may grant unfiltered metadata; caller-facing discovery remains filtered and the invoked endpoint still authorizes the caller. This supersedes the prior central-only/no-local-registry and empty-composed-root directions, not the central authority's own API.
- **MCP uses current clients and the host's one service identity** (#625, #626, [ADR 0051](docs/decisions/0051-mcp-uses-service-identity.md)): `AddMcp()` now composes the Registry HTTP participant with the Process and Queryable HTTP clients instead of the parked combined client/Platform stack. Caller-filtered general tool discovery stays separate from the full hydrated Registry used for stable metadata and binding lookup; a Process result supplies its own required/available step names, with immediate hand-offs carrying the target's pinned version and later state reads following that version. MCP tools propagate process-id scopes without copying credentials, and real signed-JWT TestServer flows verify caller filtering, exchanged tokens, protected state and hand-offs. MCP `initialize` reports `AddKaleido()`'s `ServiceName` and `ServiceVersion`; separate `ServerName`/`ServerVersion` options, assembly-version fallback and URL-based step continuation are removed. Old MCP identity configuration keys fail at startup, while the Registry's separate `BuildVersion` remains unchanged. Other MCP options now use `IKaleidoOptions` binding and a snapshot of tool-list inputs.
- **Explicit HTTP host endpoint composition** (#624, [ADR 0050](docs/decisions/0050-explicit-http-host-mapping.md)): the old automatically mapped `MapKaleidoHttp()` gives way to `Kaleido.Hosting.Http`'s `app.MapKaleido().MapProcess().MapQueryable()` for service capabilities or `app.MapKaleido().MapCentralRegistry()` for a dedicated control Registry. The public `IKaleidoHttpEndpointBuilder` carries one shared route group and conventions while each owner keeps its own route/auth/JSON behavior. Mapping alone neither selects a provider nor publishes a service; cross-service discovery still uses the central Registry through explicit participation. Direct `MapProcessor()`, `MapQueryable()` and `MapKaleidoControlRegistry()` remain available; old per-service local Registry routes do not return.
- **One explicit provider per store** (#559, [ADR 0049](docs/decisions/0049-one-provider-per-store.md)): `Kaleido.Provider` is now a dependency bundle with no hidden store choice. The concrete in-memory Process state, neutral admission and Eventing outbox stores and their tests moved to `Kaleido.Provider.InMemory`, which owns aggregate `AddInMemoryProviders()` and individual `AddInMemoryContextProvider()`, `AddInMemoryOutboxProvider()` and `AddInMemoryIdempotencyProvider()`. Selecting a different provider for the same store conflicts regardless of order; repeating the same choice is idempotent. Singleton memory stores still warn when constructed and lose records on restart. Hosts previously importing the temporary base-Provider registration must reference `Kaleido.Provider.InMemory` explicitly. No store interface, persisted event/replay string, error-code value or SQLite schema changed.
- **SQLite provider on current neutral stores** (#623, #587, #620): the one `Kaleido.Provider.SQLite` implementation now persists Process state/transactions, opaque Process.Server idempotency replay bytes, Eventing outbox and typed Registry.Server registrations. Process-specific CLR store/entity names align with the `Process*` contracts, and origin `ServiceVersion` and hand-off `TargetProcessorVersion` are stored independently. Explicit `AddSqliteProviders(connectionName)` selects the three service stores; single-store `AddSqlite*Provider(connectionString)` methods and `AddSqliteRegistryProvider(connectionString)` preserve mixed-provider and authority choices without hidden defaults. Fresh SQLite host/restart tests prove pinned target version, replay bytes and outbox retention plus state/event rollback; a legacy database needs deliberate schema migration (no old status/JSON replay conversion or automatic truncation). SQLite remains a local reference implementation; #558 still owns concurrent-writer WAL and shared in-memory lifetime.
- **Temporary explicit Provider checkpoint** (#598, [ADR 0048](docs/decisions/0048-explicit-provider-registration-without-default-stores.md)): removed hidden memory defaults and first wired the three store contracts. Its temporary base-package placement and durable-over-memory ordering were superseded by #559/[ADR 0049](docs/decisions/0049-one-provider-per-store.md); use the final `Kaleido.Provider.InMemory` APIs above.
- **Published-route Process HTTP client** (#622, #620): `Kaleido.Process.Http.Client` implements the neutral `Kaleido.Process.Client` factory through the shared gateway credential/correlation pipeline. It resolves current or pinned Process execute/state/step operations from the participant's already-hydrated **unfiltered** Registry, rejects missing/ambiguous/unsafe bindings before network, converts typed neutral requests at the HTTP boundary, and refuses answers from a different service version. Every execution sends a stable key; only this named client retries transient keyed POST failures, while 409/422/unknown outcomes surface to callers. Per-hop headers name the service and step actually calling; inbound caller credentials may be exchanged, never forwarded as an upstream step. Direct TestServer cases use a real published Registry and a worker without local Process to prove current `3` versus pinned `2` after authority stops, plus a signed inbound-JWT → exchanged-token versioned hand-off and keyed replay. The old combined HTTP/Platform client, Provider/SQLite/MCP and full #585 gate remain deferred.
- **Neutral Process outbound client contracts** (#621): `Kaleido.Process.Client` now owns the remote Process client and service/version-pinned factory interfaces, independently of HTTP, Platform and the central Registry participant. Calls take existing neutral typed `ProcessRequest` (or a typed/by-name step with optional process id and logical idempotency key) and return `ProcessResult`; state reads return `ProcessStateSnapshot?`. No duplicate HTTP step-result wrapper or `JsonElement` input crosses this contract. The factory can target the current version for a new process or the `TargetProcessorVersion` persisted by a hand-off (#620) for continuation; Registry binding selection, JSON conversion, credentials and keyed HTTP retries belong to the later Process.Http.Client #622 owner.
- **Local Process ASP.NET endpoints** (#618): `Kaleido.Process.Http.Server` now maps versioned multi-step, typed per-step and state routes through a public `MapProcessor()` over the generic Process runtime and the Process.Http input envelopes. Responses reuse neutral `ProcessResult` and `ProcessStateSnapshot`, including the pinned target version of a hand-off; they do not duplicate Platform step/Registry metadata or `executeUrl`. Caller-scoped continuation, typed validation, per-step authorization, explicit store choice, Process-specific conflict/recovery errors and an HTTP-owned opaque idempotency replay format live in this adapter. A standalone TestServer runs with real signed JWTs and no central Registry participant; the generic shared HTTP filters leave unrelated host routes untouched. Obsolete Platform response factories, old Registry-backed hand-off resolver and their replaced fixtures are removed. Outbound Process client, SQLite provider, composed Hosting/MCP and the full #585 gate remain later units.
- **Version-pinned Process hand-offs** (#620, ADR 0040): `ProcessResult.ServiceVersion` identifies the executing service; `ProcessStepHandlerResult.HandOff(target, result, stepName)` now requires the target result's actual version, and the origin persists and returns `TargetProcessorVersion` through `ProcessContext`, `ProcessResult`, `ProcessStateSnapshot` and Process events. A hand-off without a valid target version is rejected rather than silently resuming against whatever target version is current later. Step and next-step identities remain neutral names; no URL, JSON or new response view moves into Process. The Process HTTP server #618 and outbound client must consume the pinned version in their own later gates.
- **Process HTTP input ownership** (#617, [ADR 0047](docs/decisions/0047-process-response-step-identity-registry-owned-bindings.md)): `Kaleido.Process.Http` now owns the HTTP `ExecuteProcessRequest`/`ProcessStepRequest` and `ExecuteStepRequest<T>` bodies formerly in Platform, alongside versioned routes and declared Registry bindings. Raw JSON step input stays at this transport boundary; the upcoming ASP.NET adapter must authorize and convert every step to a typed generic `ProcessRequest` before execution. No HTTP-specific execute/state response DTO, `executeUrl` or Registry metadata copy is added; generic `ProcessResult`/`ProcessStepResult`/`ProcessStateSnapshot` supply the shared results. The Process HTTP server #618, outbound clients, old Platform and full-solution gate remain later #585 units.
- **Transport-neutral Process state and step outcomes** (#619, [ADR 0047](docs/decisions/0047-process-response-step-identity-registry-owned-bindings.md)): generic Process now projects `ProcessContext` to `ProcessStateSnapshot` with only the current state, required/available step names, pending information and step execution evidence; it excludes store-only version/request ids. `ProcessStepHandlerResult.HandOff(target, result, stepName)` derives the hand-off from an existing `ProcessResult.Steps` entry without a duplicate public step-outcome type. No JSON, HTTP response shape, `executeUrl` or Registry binding moves into generic Process. Old Platform response DTOs are not the new transport-neutral API; Process.Http wire (#617), ASP.NET server (#618), outbound clients and provider/full-solution gates remain later #585 units.
- **Queryable outbound client contracts and HTTP routing** (#615, #616, [ADR 0046](docs/decisions/0046-neutral-queryable-outbound-client-requests.md)): `IKaleidoQueryableClient` and its service/version factory move from the old combined Client project into `Kaleido.Queryable.Client`. Public query calls take generic Queryable `QueryRequest` / `QueryRequest<TParameters>`, not HTTP `QueryApiRequest`; results stay `QueryResult<T>`. The new `Kaleido.Queryable.Http.Client` adapter converts requests to `Kaleido.Queryable.Http` wire bodies and sends the source/view's published `query`/POST operation from the participant's already-hydrated **unfiltered** Registry, after validating its path under the selected service version's gateway route. `AddQueryableHttpClient()` is explicit and installs no Registry participation or per-query authority lookup; local `AddQueryable()` remains independent. Scoped TestServer clients cover current/pinned routing, missing and unsafe bindings, and a real inbound JWT → exchanged-token remote Queryable call.
- **Registry publication and explicit participation** (#610, #611, [ADR 0045](docs/decisions/0045-registry-publication-build-identity-and-snapshot-versions.md)): `Kaleido.Registry` now owns only Core-dependent portable Process/Queryable publication and read contracts. `Kaleido.Registry.Server` owns the typed model-backed authority/store/cache; `Kaleido.Registry.Http.Server` maps the independent authority through direct TestServer coverage. Process/Queryable catalogs project Registry descriptions once, while their installed HTTP wire adapters contribute only callable bindings. `Kaleido.Registry.Client` owns neutral opt-in publication/hydration and `Kaleido.Registry.Http.Client` calls fixed Registry HTTP endpoints through the separately migrated shared `Kaleido.Http.Client` credential pipeline. Registration identity now includes the service application's Product `BuildVersion` (before `+` metadata) alongside route/state `ServiceVersion`; authority snapshot tokens are opaque and HTTP presents weak ETags. `AddProcess()`/`AddQueryable()` alone never participate; `AddRegistryHttpParticipation()` opts in, and reader-only hosts hydrate without registering empty services. **Preview API change:** the unshipped JSON-hash revision/store API has been replaced; the old SQLite provider, dynamic Process clients, Process ASP.NET server, MCP and full solution/pack remain later #585 gates. There is no released Registry data to migrate.
- **Generic ASP.NET HTTP server ownership** (#608): `Kaleido.Http.Server` now owns only ASP.NET endpoint filters, JSON body binding, correlation, authorization and generic error handling, without Platform, Process, Queryable or central Registry project dependencies. `AddHttp()` accepts `KaleidoHttpServerOptions` for correlation-header trust; Process message/idempotency settings and conflict/recovery responses are parked with Process.Http.Server, Queryable routes with Queryable.Http.Server, and combined `MapKaleidoHttp()` composition with Hosting.Http. Those higher adapters and composed endpoints are not yet runnable under this checkpoint.
- **Local Queryable HTTP endpoints** (#609): `Kaleido.Queryable.Http.Server` now maps versioned source/view POST routes using local Queryable registrations, `Kaleido.Queryable.Http` request bodies and generic Http.Server filters. `MapQueryable()` requires no central Registry participation and uses neutral Server authorization settings; a standalone TestServer suite covers live local queries, paging, invalid filters, declared roles and unrelated host endpoint isolation. Combined `MapKaleidoHttp()` Hosting composition and Process/Registry adapters remain separate later gates.
- **Queryable-owned HTTP request contracts** (#607): `Kaleido.Queryable.Http` now owns `QueryApiRequest`/`QueryApiRequest<TParameters>`, `QueryApiBody` and its filter/sort/page shapes, `QueryApiBodyExtensions.ToApiBody()` and versioned `QueryableContractUrls`. They move from Platform/legacy Http with the same JSON property names, filter-value conversion, enum casing and route strings; inbound endpoint mapping and Registry-published source/view metadata live in separate Queryable.Http.Server and Registry-contract owners. The generic Queryable runtime and shared Http base have no upward dependency on this package.
- **Shared HTTP wire ownership** (#606): `Kaleido.Http` now owns the versioned route prefix, HTTP correlation headers and sanitizer, read-only JSON options, and the structured HTTP error body/codes formerly in `Kaleido.Platform`. HTTP literal header/error values and JSON casing/string-enum behavior are unchanged; `KaleidoHttpRoutePrefix` and `HttpHeaderSanitizerExtensions` are documented public utilities for cross-project HTTP adapters. The generic HTTP package no longer depends on Platform. Process, Queryable and control-Registry-specific route helpers have been Git-moved toward their own `.Http` owners but their higher project/test gates remain pending; this is **not** a completed HTTP endpoint or client migration.
- **Neutral Server and console-hosted capability execution** (#596, #597, #603, #604, #605): the existing Server.Next authorization options and mode are reconciled into the final `Kaleido.Server`; `KaleidoAuthorizationMode` moves from `Kaleido` to `Kaleido.Server`. Former ASP.NET Server files move to their HTTP/Registry owners, whose migrations are not yet complete. `Kaleido.Process.IProcessorRuntime` and its neutral `ProcessRequest`/`ProcessorRequest`/`ProcessResult`/`ProcessStepResult` models, and `Kaleido.Queryable.IQueryableService`, become public host invocation contracts; concrete engines and local catalogs stay internal. `Kaleido.Hosting.AddCapabilities()` composes authorization defaults, Eventing and discovered Process/Queryable capabilities and checks explicitly chosen stores, with no HTTP or mandatory central Registry client. A non-web `Kaleido.Hosting.FunctionalTests` host starts and invokes both public APIs; HTTP/Provider/Registry integrations remain separate later units.
- **Generic Process namespaces and neutral server admission** (#589, #587, #600, #602, [ADR 0044](docs/decisions/0044-process-server-idempotency-ownership.md)):
  - Generic Process types now live under `Kaleido.Process` and project-relative namespaces. ProcessorContext is now `Kaleido.Process.Context.ProcessContext`; KaleidoConcurrencyException becomes `Kaleido.Process.Exceptions.ProcessConcurrencyException` (same `pro_process_conflict` value). IKaleidoContextStore/InMemoryKaleidoContextStore become `IProcessContextStore`/`InMemoryProcessContextStore`; IKaleidoTransactions, IKaleidoTransaction and NoKaleidoTransactions become `IProcessTransactions`, `IProcessTransaction` and `NoProcessTransactions` under `Kaleido.Process.Storage`. ProcessorServiceCollectionExtensions becomes `ProcessServiceCollectionExtensions`. Stable persisted property names, event discriminators, error codes and metric strings do not change.
  - `AddProcess()` does **not** register in-memory context or idempotency stores; the later Provider's `AddInMemoryProviders()` is explicit. Process owns context/transaction contracts, not idempotency. State and transition events are atomic only when state and outbox join the same provider session/transaction, regardless of technology; the same database by itself is insufficient.
  - `Kaleido.Process.Server.Idempotency` now owns `IProcessIdempotencyStore`, `IdempotencyRecord`, `IdempotencyState`, `IdempotencyReplay` and `InMemoryProcessIdempotencyStore`. Completed replay holds a format identifier and opaque bytes, not HTTP status/JSON. `AddIdempotencyStore<T>()` is explicit on Process.Server. Existing HTTP, SQLite and Provider integrations remain unmigrated (#587); do not assume compatibility or migrated replay rows. Every service requires `ServiceVersion`, but nullable persisted `ProcessKey.ProcessorVersion` and `ProcessContext.ProcessorVersion` still permit legacy reads; no stored state was rewritten.
- **Foundation identity and shared authorization declarations** (#586, [ADR 0043](docs/decisions/0043-required-service-identity-and-shared-authorization-declarations.md)):
  every `AddKaleido()` service now needs a valid `ServiceVersion` from code or configuration; unversioned services no longer start. `KaleidoServiceOptions.InstanceId` is internal and generated per running instance, not set by consumers or JSON. `KaleidoAuthorizationAttribute` moves to `Kaleido.Registry` with `AuthorizationMetadata`, both in the Core package; update namespaces/package references when consuming the declaration.
- **Package boundaries, central registry and versioned gateway routes** (#581,
  [ADR 0039](docs/decisions/0039-protocol-neutral-package-boundaries.md),
  [ADR 0040](docs/decisions/0040-central-registry-only-and-versioned-routes.md)):
  - `Kaleido.Http.Abstractions` becomes `Kaleido.Platform` (published contracts); the old HTTP
    endpoint package `Kaleido.Http` becomes `Kaleido.Http.Server`, while `Kaleido.Http` now owns only
    shared route/URL shapes. Neutral clients and registration move to `Kaleido.Client`; shared ASP.NET
    services move to `Kaleido.Server`. `Kaleido.Http.Mcp` becomes `Kaleido.Mcp`; the control registry
    becomes `Kaleido.Registry` plus `Kaleido.Registry.Http`. Update package references, namespaces,
    DI extensions and public API baselines together. At that earlier checkpoint gRPC projects were placeholders;
    #560 below now supplies production packages under capability and transport owners.
  - This earlier preview described mandatory `AddControlRegistryClient()` before `MapKaleidoHttp()`; the explicit-participation decision in ADR 0045 supersedes it. A local Process/Queryable host maps versioned HTTP routes without a central client. `AddRegistryHttpParticipation()` opts in to central publication/hydration through the fixed Registry HTTP client; `MapKaleidoHttp()` Hosting composition and Process ASP.NET mapping remain later #585 gates.
  - The earlier `AddHttpClients()` dynamic Process/Queryable client and MCP description remains a **planned higher migration gate**. The processed shared `Kaleido.Http.Client` now owns only the gateway address, safe-read resilience and caller credential pipeline; `Kaleido.Registry.Http.Client` calls fixed Registry endpoints. Do not treat the old `Kaleido:Clients` or keyed remote factories as an available replacement before their capability-owned clients and MCP adapters migrate.
  - The registry host uses HybridCache (`Kaleido:Registry:Cache`) over its authoritative store, with
    an optional distributed tier. `AddDistributedRegistrySnapshots()`, the old public
    registry snapshot-store seam and per-host fan-out are removed; a failed cache read falls back
    to the store. Registrations publish only logical versioned gateway routes, never instance
    addresses. The neutral selector has tested seams for gRPC preference and safe fallback;
    at that checkpoint clients used HTTP only; #560 below adds explicitly selected gRPC clients with no cross-protocol fallback.
- **What a call made for a caller carries: forwarded, or exchanged by the host's own handler** (#574,
  [ADR 0038](docs/decisions/0038-the-authentication-model.md)).
  - `Kaleido:OnBehalfOfCalls` (`KaleidoClientOptions.OnBehalfOfCalls`): `Forward` (the default) sends the
    caller's token unchanged; `Exchange` sends the token the host's handler set for the caller, and refuses a
    call carrying none or the inbound one (`httpclient_caller_token_not_exchanged`). An anonymous caller's
    call carries nothing; the service's own calls keep what the host's handlers set.
  - `AddKaleidoClientHandler<THandler>()` adds a standard `DelegatingHandler` to every Kaleido client (and
    no other); `KaleidoCallContext.Of(request)` gives it the call's purpose, caller and inbound token.
  - `AddMcp()` requires `Exchange` (`mcp_on_behalf_of_calls_not_exchanged`): the agent's token is never
    passed through.
  - **Breaking:** the IKaleidoCallCredentialProvider seam (KaleidoCallCredential, KaleidoCallCredentialRequest,
    KaleidoCallCredentialKind), AddCallCredentials&lt;T&gt;() and ForwardCallerToken() are removed, with
    `httpclient_configured_credential_for_caller` and `mcp_call_credentials_not_configured`. A host without
    handlers now forwards the caller's token on a caller's calls instead of its own client credentials.
- **One authorization path: ASP.NET Core's** (#574).
  - Generic execute, resumes and registry/MCP discovery check a capability's declaration as the same
    ASP.NET `AuthorizationPolicy` the typed routes attach (an authenticated user, `RequireRole` for its
    roles, its named policy), with `IAuthorizationService` on `HttpContext.User`. The host's own
    `IAuthorizationHandler`s now decide those paths too, as they already decided the typed routes.
  - `AddHttp()` registers ASP.NET's authorization services (`AddAuthorization()`).
  - **Breaking:** `KaleidoCorrelationContext.CallerRoles` and `CallerIsAuthenticated` are removed: roles and
    authentication are read from the principal, never copied. Code that read them reads
    `HttpContext.User` (or authorizes with an ASP.NET policy).
- **Services may share one database; services write events, one relay publishes them** (#552,
  [ADR 0036](docs/decisions/0036-stores-scoped-by-service-and-a-shared-outbox-relay.md)).
  - **Every record is scoped by the service and its version:**
    - `KaleidoServiceOptions.ServiceVersion` is new: optional and opaque, it starts with an ASCII
      letter or digit, then letters, digits, `.`, `-` and `_` (`invalid_service_version` otherwise).
    - Process state is keyed by `ProcessKey(ProcessorName, ProcessorVersion, ProcessId)`: the origin and
      the target of a hand-off keep their own process under one id, and a process of one version is not
      found by another (`pro_process_not_found`).
    - Idempotency records are scoped by the version (the record key is now `v2:`, so keys recorded
      before do not replay) and name their `ProcessorName`/`ProcessorVersion`.
    - Events carry `ServiceVersion`, and process events carry `ProcessVersion`, the version of the state
      they describe. There is no ordering guarantee: order a process's events by it.
    - Central registry records and capability revisions include the version (old host snapshot keys were removed by #581).
  - **Every service writes every event** to its outbox store (entries tagged `ServiceName`/`ServiceVersion`)
    and needs no publisher. `AddOutboxRelay<TPublisher>()` runs the relay on one host per outbox database
    (a service, or a host with nothing else), which drains every service's entries.
  - **The `kaleido-outbox` health check** (every service) reports `Degraded` when no relay heartbeat was
    seen within `Kaleido:Events:RelaySeenWithin`, or when there is a backlog (`BacklogMaxAge`,
    `BacklogMaxCount`).
  - **Breaking:**
    - The former IKaleidoContextStore.LoadAsync takes a `ProcessKey`, and stores must keep the scope.
    - `IKaleidoOutboxStore` gains `RecordRelayAsync` and `GetStatusAsync`.
    - `AddEventPublisher<T>` is replaced by `AddOutboxRelay<TPublisher>()`, and there is no default
      publisher.
    - The host's own outbox (`AddOutbox<T>`, a public `IKaleidoOutbox`) and direct publication
      (`AddDirectPublication`) are removed.
    - An outbox store is chosen by every service, a query-only one included.
    - SQLite databases must be recreated (new key columns, service columns, `OutboxRelays`).
- **A hand-off answers with the target's next steps** (#198). The step that hands off now passes the
  target's answer: `ProcessStepHandlerResult.HandOff(targetProcessorName, targetResponse)`, where
  `targetResponse` is the Kaleido client's response from the target's step (it implements the new
  `IHandOffContinuationSource`). A typed step adds its own result:
  `HandOff(targetProcessorName, targetResponse, response)`.
  - **What the caller gets:** on that request, `requiredStep` (with the target's questions and
    exchange id), `availableSteps` and `notice` are the target's, with its execute URLs. They are
    resolved against the target's registry as this host's client reads it, and checked for the caller
    (#524). The step's business messages are the target's, and its framework messages are carried as
    the step's runtime messages. A caller continues on the target with no second call.
  - **What is refused:** handing off with an answer whose step did not complete is a process
    violation (`pro_invalid_hand_off`).
  - **What is unchanged:** the saved state, the events, the origin's state endpoint and later
    requests keep only the target's name.
  - **Breaking:**
    - `HandOff(string, params ProcessMessage[])` is removed;
    - `IProcessStepHandlerResult.TargetProcessorName` is replaced by `HandOffContinuation`;
    - `KaleidoNotice` moved from `Kaleido.Http.Abstractions` (namespace `Kaleido.Http`) into core
      (namespace `Kaleido`); its JSON is unchanged.
  - **MCP:** the adapter uses the steps in the response instead of reading the target's state.
- **MCP telemetry: a refused tool call is not an error** (#525). `kaleido.mcp.outcome` has a new value,
  `refused`, for the caller's request refused (invalid arguments, an unknown tool, a conflict, a confirmation
  the client cannot ask for, no pending questions, or `mcp_service_error` with a 4xx): its span is no longer
  an error and it is no longer counted as `error`. `kaleido.error.code` is always one of the adapter's
  tool-call codes (`mcp_internal_error` for anything else); it could carry a downstream service's code, an
  open-ended metric dimension.
- **MCP: `answer_information_request` requires its `answersToken`** (#516). A missing, unreadable or
  forged token, or one for another process or request, is refused with `mcp_invalid_arguments` and the current
  questions with a fresh token; the answers were submitted under the current exchange before, which let
  answers to earlier questions pass for answers to these.
- **Every state the MCP adapter hands to the client is protected** (#516): the state of an answers form,
  the `answersToken` and the state of a confirmation form were plain base64 JSON, so a client could read,
  change or replay them. They are now protected like the guided-lookup state (ASP.NET Data Protection:
  encrypted, signed, bound to the caller, valid 30 minutes; one purpose per kind). Instances behind a load
  balancer share one key ring for every form, not only lookups. **Telemetry renamed:**
  `kaleido.mcp.lookup_states_refused` is `kaleido.mcp.states_refused`, and its tag
  `kaleido.mcp.lookup_state.refusal` is `kaleido.mcp.state.refusal`, with a new `kaleido.mcp.state.kind` tag
  (`lookup`, `continuation`, `answers`, `confirmation`).
- **`[Pageable]` limits are required** (#519): `DefaultSize` and `MaxSize` must both be greater than zero, and
  `DefaultSize` no greater than `MaxSize`; otherwise startup fails with `qry_invalid_registration`, naming the
  capability and both limits. A bare `[Pageable]` returned empty pages with a non-zero `TotalCount` and refused
  every explicit size; a default above the maximum was silently clamped.
- **New query codes for operators that are not filter values** (#519): an unknown or undefined logical
  operator is `qry_invalid_logical_operator` and sort direction `qry_invalid_sort_direction` (both were
  `qry_invalid_filter_value`); an unknown filter operator is `qry_unsupported_operator`.
- **11 public error codes that nothing raised are removed** (#518), so 1.0 promises no error that cannot
  occur. From ProcessorErrorCodes: PropertyNotFound (pro_property_not_found), ConversionFailed
  (pro_conversion_failed), ConsistencyViolation (pro_consistency_violation), DependencySatisfied
  (pro_dependency_satisfied), HandlerExecutionFailed (pro_handler_execution_failed), ExceptionThrown
  (pro_exception_thrown) and ProcessMessage (pro_process_message). From QueryableErrorCodes:
  InvalidParameterType (qry_invalid_parameter_type; parameter failures are `qry_invalid_parameter_value`
  and `qry_missing_parameter`), InvalidSearchNode, EmptySearchGroup and MissingSearchText (the query
  model has no search nodes or groups). Code that names them no longer compiles. CI now fails on a public
  error code that nothing raises, or one that ERROR_CODES.md does not list.
- **A caller is never described a step or a query they may not use** (#524, ZeroTrust and
  Authenticated):
  - the registry's relationship lists (`dependencies`, `availableAfter`, `availableUntil`) list only
    the steps the caller may run;
  - the execute, per-step and process-state responses list only the next steps the caller may run;
    a required step they may not run gives `requiredStep: null`, and a list none of which they may
    run is empty; either way a new `notice` (`KaleidoNotice`, code `pro_not_permitted`) says so
    without naming a step;
  - a step input whose lookup names a query the caller may not use keeps the input, without the
    lookup, with a `notice`. A query on another service is checked by the rules its registry
    publishes to this host's client: hosts that check each other's lookups share policy names.
  - The MCP adapter passes the notice on and tells the agent not to guess another step.
- **A step whose outcome cannot be saved is answered as having run, and is recovered** (#537, [ADR 0034](docs/decisions/0034-unsaved-step-outcomes.md)):
  when the save fails after the handler returned, the step is no longer recorded as a failed step
  (with a second save) or answered as a generic error.
  - **Answers:** `503 pro_outcome_pending_recovery` (the outcome is kept and saved when the store is
    back), `500 pro_outcome_not_saved` (it could not be kept) or `409 pro_outcome_not_saved` (another
    request changed the process meanwhile; this was `pro_process_conflict`). A keyed retry gets
    `pro_idempotency_outcome_unknown`.
  - **Recovery:** an in-memory recovery service saves kept outcomes once the store is back; until
    then every step on the process is refused with `409 pro_process_recovering`, so the handler is
    never run twice. A restart loses pending outcomes; each one that is not saved is logged at
    Critical with what to reconcile.
  - **Telemetry:** `kaleido.processor.step.outcome_unsaved`, `kaleido.processor.recover` and the
    `outcomes_unsaved` / `outcomes_recovered` / `outcomes_parked` counters. A step's decision is
    recorded only once it is saved.
  - **MCP:** the agent is told the step ran and not to repeat it, and a failure to read where a
    completed step continues no longer reports the step as failed.
  - **Contributors:** source rule KAL0022 reports one `try` whose `catch` handles the failure of an
    operation with an effect and of a later operation on another dependency together. It found two more
    instances, fixed: after a completed step, the MCP adapter no longer reports the step as failed when
    the client cannot show its questions or the answers cannot be submitted (a note instead), and the
    event relay no longer abandons the rest of a batch when recording one entry's attempt fails.
- **A cancellation is the caller's token firing, not an exception type** (#517). An
  `OperationCanceledException` that no token of the caller raised (a downstream or database timeout,
  an `HttpClient` timeout) is now a failure everywhere:
  - a step whose handler times out is recorded and answered as `exception` (retryable), not `canceled`;
  - a query records a failure, not a cancellation;
  - the HTTP transport answers 500, where it wrote an empty 200;
  - the MCP adapter returns an error result to the agent;
  - the outbox, the relay and the idempotency finalization log it instead of letting it escape.

  A request the client aborted is still not an error. KAL2004 and KAL0018 accept
  `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)` before a
  catch-all.
- **An ended process admits no further step** (#512, #534, [ADR 0033](docs/decisions/0033-process-lifecycle-and-admission.md)):
  admission now reads the process state, not only the step graph. A step sent to a process that is
  `complete`, ended in `businessFailure` or was handed off is refused with the new
  `pro_process_ended` (status `pending`); the state lists no available step, as before. After a
  hand-off, the target owns the process: this service runs none of its steps (a local step used to
  run and erase the target), except when the target hands the process back (its calling processor is
  the target), which reopens it here. `Failure()` is a hard stop: start a new process.
- **`ProcessStepHandlerResult.Complete()` ends a process whatever its rules still offer** (#534):
  `Complete(messages)` and `Complete(response, messages)`, with `IProcessStepHandlerResult.CompletesProcess`.
  A result that completes the process cannot require a next step. The new consumer analyzer
  KAL2022 reports one returned for an entry step.
- **One status model: where the process is, and what happened to the step** (#536):
  - The StepExecutionOutcome enum is removed: it duplicated `StepExecutionStatus`. The step answer
    (`StepExecutionResponse`) carries `Status` (JSON `status`) instead of `Outcome` (`outcome`), with
    the detailed values: `completed`, `rejected`, `validationFailed`, `failed` (business failure),
    `exception` (a defect; retry), `canceled`, or `pending` for a submitted step that did not run.
    Code reading `outcome` reads `status`; a former `failed` is now `failed`, `validationFailed` or
    `exception`. The MCP adapter's own `outcome` field carries these values.
  - `ProcessExecutionState` loses `ProcessViolation`, `Exception` and `Canceled`, which nothing sets:
    a step that breaks a process rule, throws, fails validation or is cancelled leaves the process
    as it was, and only the step's status records it. A request abort no longer moves the process
    to `Canceled`. The remaining values renumber (strings are unchanged); SQLite stores holding a
    removed value must be recreated.
  - `StepExecutionStatus.Skipped` is removed (never recorded), and a validation failure is now
    recorded in the history as `ValidationFailed` (it was `Exception`).
  - The `StepCompleted` event carries `Status` (was `ExecutionStatus` and `Outcome`); it keeps
    `DecisionType`, and `PlanBuilt` keeps `CandidateStatus`: `ExecutionDecisionType` and
    `StepCandidateStatus` are the events' audit vocabulary, not part of the transport answers.
- **Invalid hand-offs, dead step graphs and process violations are no longer silent** (#522):
  - `ProcessStepHandlerResult.HandOff` refuses a null, empty or blank target (`ArgumentException`).
    A hand-off to the service itself is a process violation (`pro_invalid_hand_off`), no longer a
    local continuation.
  - A cycle through `DependsOn` and `AvailableAfter` together (either one alone, or mixed) fails
    startup with `pro_invalid_registration`: its steps could never become available. `AvailableUntil`
    takes no part in cycles.
  - A process violation (an invalid next step or information request, a hand-off to itself) behaves
    like an unexpected error: the step is recorded as `Exception`, the process keeps its state and
    next steps, and the step can be retried once the handler is fixed. It no longer moves the process
    to `ProcessViolation` with the step recorded as completed.
- **`FrameworkErrorCodes.DataConversionError` is removed** (#505): nothing raised
  `data_conversion_error`; value conversion failures are `argument_error` or
  `qry_invalid_filter_value`, as before. Code that names the constant no longer compiles.
- **Two error codes take their area prefix** (#447, [ADR 0032](docs/decisions/0032-public-api-at-1-0.md)):
  `ProcessorErrorCodes.MissingStepResult` is now `pro_missing_step_result` (was `missing_step_result`)
  and `HttpClientErrorCodes.MissingBaseUrl` is now `httpclient_missing_base_url` (was
  `missing_base_url`). Code using the constants is unaffected; code comparing the strings changes. The
  public API was reviewed type by type (kept current until 1.0); every other public type is kept.
- **Information requests have an exchange identity** (#442,
  [ADR 0031](docs/decisions/0031-information-requests-have-an-exchange-identity.md)): Kaleido issues
  `InformationRequest.ExchangeId` every time a handler requires information (a value the handler
  sets is replaced; the rounds of one request share it), and every `IInformationStep` declares
  `ExchangeId` next to `InformationRequestId` and `Items` (KAL2012). Answers must echo the
  `exchangeId` received with the questions; answers to an earlier exchange - even of the same
  questionnaire with the same item ids - are rejected with the new `pro_information_response_stale`
  before any handler runs. The MCP adapter captures the id when it shows questions and submits it;
  the agent now gets an `answersToken` with every set of questions and passes it back.
- **Idempotency admissions are fenced; an unknown outcome is kept** (#441, ADR 0019 amendment): custom
  implementations of the former IKaleidoIdempotencyStore change. `IdempotentResult` and `IdempotentResultState`
  move to `Kaleido.Storage`; `IdempotentResult` gains `AdmissionId` (set on admission);
  `CompleteAsync` returns `Task<bool>` and updates only the record still in progress under that
  admission id (never inserts); `ReleaseAsync(key, admissionId)` returns `Task<bool>` and deletes only
  that admission's in-progress record; a new state `OutcomeUnknown`. On HTTP, a 4xx releases the key,
  a 5xx or an exception marks the outcome unknown (a retry gets `pro_idempotency_outcome_unknown` at
  once), and a store failure while finalizing is logged instead of changing the answer. An admission
  in progress and an unknown outcome are kept for the new
  then-current HTTP unknown-outcome retention option (default 7 days), separately from the
  replay `IdempotencyRetention`. The SQLite `IdempotentResults` table gains an `AdmissionId` column:
  recreate development databases.
- **Options are immutable; configuration overrides code** (#445,
  [ADR 0030](docs/decisions/0030-options-are-immutable-configuration-overrides-code.md)): every options
  type is a record with `init` properties, and the registrations take an optional options object
  instead of a configure lambda: `AddKaleido(configuration, new() { ServiceName = "orders", Assemblies = [...] })`,
  `AddHttp(new() { ... })`, `AddOpenTelemetry(new() { ... })`, `AddMcp(new() { ... })`.
  The service and MCP options builders are removed; `MapKaleidoHttp()` no longer takes options (#581).
  Each registration lays its configuration section over a copy of the object from code, so
  **configuration now wins over code** setting by setting (it was the other way round); `Kaleido:Http`
  is the HTTP options section (`Kaleido:Http:Map` was removed with the map options in #581). Kaleido no longer adjusts what it is given: a blank MCP
  `ServerName`/`ServerVersion`, a blank or repeated `ListedTools` name and `Instructions` together
  with `InstructionsFile` now fail startup (`mcp_invalid_options`) instead of being replaced, trimmed
  or ignored; HTTP and client settings are validated at startup (`invalid_http_options`,
  `httpclient_invalid_options`), and a configured value that cannot be read is an error naming it
  (`invalid_options`). KAL2006 now reads the options object passed to `AddKaleido`.
- **Capabilities have no version** (#474, [ADR 0029](docs/decisions/0029-capabilities-have-no-version.md)):
  remove `Version = ...` from every `[ProcessStep]`, `[QuerySource]` and `[QueryView]` (KAL2001-KAL2003
  now require only `DisplayName` and `Description`). The name is the identity; a breaking change
  takes a new name, as before. The version is gone from the registry and wire contracts (step
  contract, step history, source and view responses), the process state (`StepContext`; recreate
  SQLite development databases), the events (`StepCompleted` and the `PlanBuilt` candidates no
  longer carry a step version) and the telemetry (`kaleido.processor.step_version`).
- **Stores are chosen explicitly** (#438, [ADR 0028](docs/decisions/0028-stores-are-chosen-explicitly.md)):
  a host that leaves a store it uses at the in-memory default no longer starts
  (`stores_not_chosen`): the context and idempotency stores when the service has process steps, the
  outbox store when it publishes through Kaleido's outbox. Register durable stores, or call the new
  `AddInMemoryStores()` for development and tests. Query-only services, the host's own outbox and
  direct publication are not affected.
- **The packages move together** (#431): every dependency on a sibling Kaleido package is an exact
  version (`[x.y.z]`), so upgrading one package upgrades the family, and a mixed set fails at restore
  instead of at run time (the packages share internal seams).
- **One role semantics on every surface** (#433): roles compare ordinally (case-sensitive) and are
  read from each identity's `RoleClaimType`, exactly as ASP.NET's `RequireRole` on the typed routes.
  Before, generic execute and discovery matched roles case-insensitively and only from
  `ClaimTypes.Role`, so a caller could be admitted on one surface and refused on another
  ([Authorization](docs/architecture/authorization.md)).
- **Stable MCP tool names** (#435): names are derived from the unfiltered registry, not from what
  the caller may see; when two capabilities (or a capability and a built-in tool) derive the same
  name, each gets `_` plus a hash of its own identity instead of `_step`/`_view`/`_2` numbering, so a
  name can no longer move to another capability when a caller sees fewer of them.
- **A client's route prefix must be a service name** (#434, [ADR 0027](docs/decisions/0027-forward-caller-token-kept-with-guards.md)):
  `AddHttpClients()` refuses a `RoutePrefix` (or lowercased client name) outside `[a-z0-9][a-z0-9_-]*`
  with `httpclient_invalid_route_prefix`. With call credentials registered, a client whose base URL is
  neither `https` nor loopback is logged as a Warning at startup. `ForwardCallerToken()` is documented
  as a single-audience choice; an OAuth-protected MCP endpoint exchanges the token per service.
- **Authorization is enforced by default:** `AuthorizationMode` defaults to `Authenticated`; a host
  without authentication sets `None` explicitly ([ADR 0021](docs/decisions/0021-authenticated-by-default.md), #400).
- **One credential model for outgoing calls:** IKaleidoCallCredentialProvider; an MCP host registers
  ForwardCallerToken() or its own provider ([ADR 0022](docs/decisions/0022-call-credentials.md), #403;
  replaced by `Kaleido:OnBehalfOfCalls` and the host's own handlers, ADR 0038, #574).
- **Historical store-contract split** introduced the former IKaleidoContextStore, `IKaleidoOutboxStore` and
  the former IKaleidoIdempotencyStore ([ADR 0020](docs/decisions/0020-three-store-contracts.md), #399).
- **Outbox integration** ([ADR 0023](docs/decisions/0023-outbox-integration.md), #408): the context store is
  state only (`SaveAsync(context)`); every event goes to `IKaleidoOutbox` - Kaleido's built-in outbox
  (default), the host's own (`AddOutbox<T>()`) or `AddDirectPublication()` - and the optional
  the former IKaleidoTransactions made a state change and its event atomic. `IKaleidoOutboxStore.EnqueueEventsAsync`
  is now `AddAsync`. New builder methods `AddContextStore`, `AddIdempotencyStore`, `AddOutboxStore`,
  `AddTransactions`; new startup codes `conflicting_store`, `conflicting_outbox`.
- **Event redaction separate from log redaction** ([ADR 0025](docs/decisions/0025-event-redaction-policy.md), #278):
  `AddEventRedaction(r => ...)` sets the event policy with the standard `IRedactionBuilder`
  API; the host's `AddRedaction` now applies to logs only. **Behavior change:** without
  `AddEventRedaction`, classified values in events are erased (with a one-time warning),
  even when the host has a log policy.
- **Versioning concept** ([ADR 0026](docs/decisions/0026-versioning-concept.md), #197): a version is a label;
  one live version per capability (a breaking change takes a new name); in-flight processes continue on
  the deployed definition. Fix: a step that ran keeps the version it ran with (`StepContext.Version`)
  instead of taking the deployed one at the next request.
- **Conditional questions** ([ADR 0024](docs/decisions/0024-conditional-questions.md), #235):
  `InformationItem.EnableWhen` (`InformationCondition`: question, operator, answer) and `EnableBehavior`.
  Only enabled questions must be answered; an answer to a disabled one is rejected. The MCP adapter asks
  in rounds (forms, and chat with `answersToken`) and never shows the agent the conditions. Additive on
  the wire.
- **Output descriptions for agents** (#213): new consumer rule KAL2021 (step results and view outputs
  need descriptions; an error in the samples). MCP query and step results carry `fieldDescriptions`.
- **SQLite registrations:** `UseSqliteKaleidoContextStore` is replaced by `AddSqliteContextStore`,
  `AddSqliteOutboxStore` and `AddSqliteIdempotencyStore` (one database; `connection_string_mismatch`);
  `ISqliteKaleidoTransaction` lets a host's own outbox join the SQLite transaction (#408).
- **Idempotent execution admission:** the idempotency store's `AdmitAsync`/`CompleteAsync`/`ReleaseAsync`;
  new 409 codes `pro_idempotency_in_progress` and `pro_idempotency_outcome_unknown`
  ([ADR 0019](docs/decisions/0019-idempotent-execution-admission.md), #397).
- **Repeated registration:** a second `AddKaleido()` or `AddHttp()` is a startup error (`duplicate_registration`, #400).
- **Kaleido's HTTP behavior only on Kaleido's endpoints:** no whole-host middleware or startup filter (#394).
- **Error responses:** 500 bodies and span status never carry exception text (#393); `/execute` answers
  400 for a step it cannot build (#392).
- **Public API surface:** core runtime internals and registry descriptors made internal; wire contracts
  first placed in `Kaleido.Http.Abstractions` ([ADR 0017](docs/decisions/0017-transport-contract-placement.md), #389, #390); they are now in `Kaleido.Platform` (#581).
- **Public API baseline** (#313): each package's public API is recorded in `PublicAPI.Shipped.txt` /
  `PublicAPI.Unshipped.txt`; an unrecorded change fails the build. `KaleidoHttpClientException` has
  one constructor: `(code, message, statusCode, errors = null, innerException = null)`.
- **Public API trimmed** (#313): `QueryBody`, `QuerySort` and `QueryPage` are sealed. The properties of
  `ProcessStepHandlerResult` and `ProcessStepHandlerResult<T>` can no longer be set by consumers: a
  result comes from `Success`, `Reject`, `Failure`, `HandOff`, `RequireInformation` or `Next`, so it
  cannot contradict itself (e.g. succeeded and rejected at once).
- **Cancellation tokens are required** (#313): no public async API defaults its `CancellationToken`
  any more (handlers, async sources and views, delegated sources, `IEventPublisher`, the store
  contracts, `IKaleidoOutbox`, the former IKaleidoTransactions and the Kaleido clients; the former registry snapshot-store interface was removed in #581),
  so a caller cannot silently drop cancellation. Callers pass their token; an implementation may keep
  a default. Parameters that preceded the token became required too: the by-name
  `ExecuteStepAsync(stepName, processStep, processId, cancellationToken)` (pass `null` for no
  process). `QueryApiRequest` and `QueryApiRequest<TParameters>` are sealed.
- **Analyzer rule IDs renumbered** (#416): rules removed before the first release (#401 and earlier) no
  longer leave gaps; each family is numbered contiguously. A preview's suppressions or `.editorconfig`
  severities by ID need the new number:
  - consumer: KAL2009..KAL2024 are now KAL2006..KAL2021;
  - source: KAL0005..KAL0015 are now KAL0004..KAL0014, KAL0018..KAL0023 are now KAL0015..KAL0020;
  - test: KAL1012 and KAL1013 are now KAL1011 and KAL1012.

### Added

- **Checked EF Core Queryable executor recipe** (#530): the consumer Queries guide now compiles and tests a copyable `IQueryContextExecutor<TView>` using EF Core's async `COUNT(*)`/list operators with in-memory LINQ fallback, plus optional open-generic host registration. Queryable's neutral typed client API remains as shipped in #615/#616; no EF Core dependency, new package or wire-only call surface enters the framework. Sample adoption is separate.
- **Bounded, provider-owned health** (#571, #669, [ADR 0067](docs/decisions/0067-provider-owned-datastore-and-passive-dependency-health.md)): explicit SQLite and MongoDB store registrations each add one bounded check per underlying service or Registry database, not per store interface; independently held in-memory stores and optional Redis add their own local/cache checks. Participant dependency health reads startup verification, actual-call/circuit observations or the authority's cached availability without probe-time service calls. Central completeness reports registered/expected versions and heartbeat-derived instance status from an authority-owned background summary; its store readiness no longer reads the full Registry. Outbox due counts stop at `BacklogMaxCount + 1`; custom `IKaleidoOutboxStore.GetStatusAsync(now, backlogMaxCount, cancellationToken)` implementations use that bounded store-contract signature. Health timeouts and sanitized failure descriptions bound probe cost; the existing event payload and Registry V1 contracts are unchanged. Correct current SQLite Registry provider guidance to `AddSqliteRegistryProvider` without changing the Registry store API.
- **Owner-scoped configuration** (#569, [ADR 0066](docs/decisions/0066-owner-scoped-configuration-paths.md)): the canonical configuration uses root `Kaleido` service identity, `Kaleido:Server` authorization, `Kaleido:Client` gateway/direct targets and resilience, and `Kaleido:Registry:Authority` with nested `Authority:Cache`. Other owner-scoped sections retain their own paths. OpenTelemetry's public `SectionName` identifies the full `Kaleido:OpenTelemetry` section. Defaults < code < configuration, explicit direct or central selection, host-owned secrets and the router's validated live VIP reload are documented in the [configuration reference](docs/CONFIGURATION.md) and [host profiles](docs/guide/README.md#configuration-and-host-profiles).
- **Optional combined Registry/YARP router** (#670, #553, [ADR 0065](docs/decisions/0065-optional-combined-registry-router.md)): `Kaleido.Registry.Router` adds explicit authority/router registration and mapping without changing direct targets or the external-router central mode. Only host-owned, validated service/version/VIP origins become YARP destinations; safe published Process/Queryable paths and exact existing selectors control forwarding. VIP approvals reload live, removed approvals fail closed, Unavailable services retain approved routes, and each node converges after its authority view TTL plus refresh cadence. Destination authorization remains mandatory; Registry V1 carries no origin.
- **Optional Redis cache for central Registry views** (#562): `Kaleido.Provider.Redis` selects a Redis-backed `IDistributedCache` only when an authority explicitly calls `AddRedisCache(connectionName)` after `AddCentralRegistry()`. The existing HybridCache shares short-lived derived views and immutable per-build capability documents across nodes while SQLite, MongoDB or a host-owned store stays authoritative. Distinct environments use distinct cache key prefixes; caller-filtered responses and direct-target app-only catalogs are never cached in Redis. Real Testcontainers Redis tests exercise two nodes, expiry/eviction, caller ETags, outage/restart and store-backed recovery.
- **MongoDB durable provider** (#561): `Kaleido.Provider.MongoDB` explicitly selects Process state, Eventing outbox, Process.Server idempotency and shared replica-set transactions through `AddMongoProviders(connectionName, databaseName)`, with independent per-store choices and a separately selected authoritative control Registry database. State saves compare versions, outbox claims and idempotency outcomes are fenced, and opaque replay bytes and the pinned hand-off version survive host restarts. Testcontainers replica-set tests cover real transactions, concurrency, availability and Registry store conformance; this provider never selects a store, a cache, an HTTP listener or central participation implicitly.
- **Production gRPC transport and clients** (#560, [ADR 0059](docs/decisions/0059-grpc-wire-and-dual-transport-hosting.md), [ADR 0060](docs/decisions/0060-explicit-client-transport-registration.md)): Process execution/state, Queryable source/view queries, and Registry local/central V1 discovery/control use capability-owned typed protobuf over the same neutral runtimes and stores as HTTP. `AddGrpcHosting()`/`MapKaleidoGrpc()` map a gRPC-only service or explicitly layer after HTTP composition on one TLS/ALPN host. `AddGrpcClients()` uses approved pinned direct targets or separately opted-in central hydration; an app-only Registry reader never exposes its full catalog through caller-filtered discovery. Caller credentials, bounded correlation, authorization, host-owned HTTP/2 channel pools, caller-scoped revisions and keyed Process replay are enforced across hops. Only safe gRPC reads and the same keyed Process write retry transient failures; no call probes or falls back to HTTP. The Process, Queryable and Registry `.proto` files ship in their packages; an independent Python client exercises production RPCs over TLS HTTP/2 while HTTP/1.1 reads the same Process state. A clean package-only gRPC host/client and the merged shipped-source coverage gate are part of the Release checks. Managed VIP routing and the TypeScript client remain separate work.
- **Registry V1 data contract candidate** (#647, [ADR 0057](docs/decisions/0057-versioned-registry-contract-and-public-package-boundary.md)): `Kaleido.Contracts` publishes property-only V1 Registry models, a versioned [schema](docs/registry/v1/registry.schema.json), illustrative catalog examples and a conventional PublicAPI baseline. Its public NuGet package has zero consumer dependencies while retaining the repository's private build-only analyzers/versioning/SourceLink. Existing Registry producers, clients, authority, SQLite store and MCP still speak the old unversioned preview until the separate V1 adoption work; this package does not choose Process next steps or execute validation.
- **The control registry** (#553, [ADR 0037](docs/decisions/0037-the-control-registry.md)):
  first introduced as `Kaleido.Http.Registry`, now split into `Kaleido.Registry` and
  `Kaleido.Registry.Http` (#581), and one registry for every service version.
  - **A registry host** (`AddControlRegistry()`, `MapKaleidoControlRegistry()`, a registry store:
    in-memory, `AddSqliteRegistryStore`, or the host's own `IKaleidoRegistryStore`) that services register
    with and heartbeat to; it never calls out. Several nodes share one store; after all nodes were down,
    old instances are `Unknown` for one lease.
  - **Each capability carries its version's status** (Available, Degraded, Unknown, Unavailable) in
    `GET /registry`, which is unfiltered for Kaleido hosts (`Kaleido:Registry:ReaderPolicy`) and filtered
    for anyone else to what they may use. `GET /registry/availability` and `/registry/capabilities` keep
    a host's copy fresh; `GET /registry/status` lists every instance.
  - **Services take part with `AddControlRegistryClient()`** (`Kaleido:BaseUrl`, the gateway): each
    instance registers its own capabilities and heartbeats at the registry's interval, is ready
    (`kaleido-registration`) once registered and read, and hydrates the unfiltered registry for local
    reads and route selection. A deployment shows on every host within one availability check.
  - **Trust:** registering needs `Kaleido:Registry:RegistrantPolicy` (an app-only token) and the app role
    naming the service (`Kaleido.Registrant.{service}`), or the optional `Registrants` map. The registry
    knows no address: the gateway routes each version.
  - Error codes `registry_*` ([ERROR_CODES.md](docs/ERROR_CODES.md)).
- **Deployment modes are stated** (#449): framework-dependent and self-contained publishing are
  supported; trimmed and NativeAOT publishing are not, since discovery and dispatch use reflection
  ([VERSIONING.md](docs/VERSIONING.md#deployment-modes)).
- **An enforced confirmation round in the MCP adapter** (#439): with `Kaleido:Mcp:RequireConfirmation`
  (off by default), a step declared `RequiresConfirmation` runs only after the user accepts a form the
  adapter shows (in the session, or as an MRTR round), whichever tool reaches it; declining runs
  nothing, and a client without forms gets `mcp_confirmation_required`. The agent's own claim never
  counts. It raises the bar and is documented as not being proof of consent.
- **Service text is untrusted prompt content** (#439): the MCP README's trust boundary says that
  descriptions and messages from aggregated services can try to steer the agent, and the default
  instructions tell the agent to treat them as data, never as instructions.
- **Public distribution** (#432): tagged versions are published to nuget.org with trusted publishing
  (no stored API key) as well as to GitHub Packages; every package has a signed build provenance
  attestation (`gh attestation verify`) and carries the `LICENSE` text next to `NOTICE`
  ([RELEASING.md](docs/RELEASING.md)).
- Registry caching is now at the authority (#581): `AddControlRegistry()` wires HybridCache for short-lived views and immutable revisioned capabilities, with optional `IDistributedCache` on the registry host and a store fallback. The earlier `AddDistributedRegistrySnapshots()` host cache (#275) and per-client snapshots were removed.
- Consumer guide (`docs/guide`): concepts, events and the outbox, persistence, deployment and choosing options, around one orders service whose examples are compiled, checked against the pages in CI (`tools/docs/check-guide-snippets.py`) and run by tests (#409).
- Warnings fail the build in `tests/` and in the samples; IDE code-style rules run in `tests/` and `tools/` (#406).
- The samples count full query pages with one `SELECT COUNT`; the documented EF Core executor also serves non-EF sources in the same host (#352).
- Front-door provenance on events and spans: `Origin`/`OriginTool` end to end, `CallerActor` per hop (#403).
- MCP trust-boundary, instructions-resource and integration documentation; functional trust tests (#403).
- Help links on every consumer analyzer rule; a clean-consumer package test in CI (#401).
- Release workflow publishing to GitHub Packages; `docs/RELEASING.md`; this changelog (#318).

### Changed
- **Consumer-owned authorization policy inventory** (#565): the callers guide now identifies each capability, local Registry, central reader/registrant, MCP and anonymous health gate, with host-side Entra ID, Okta and Keycloak claim-mapping examples. The Registry's refused-registration diagnostic names the current `Kaleido:Registry:Authority:*` settings. Reader and registrant policy names stay distinct and host-defined; named policy definitions remain request-time ASP.NET decisions. No framework admin feature, provider integration or runtime authorization behavior is added.
- **BaseUrl-selected central Registry participation** (#575, [ADR 0064](docs/decisions/0064-base-url-selects-central-registry-participation.md)): `AddClients()` hydrates the central Registry when configured with `Kaleido:BaseUrl`, and an `AddHosting()` capability publisher registers and heartbeats even without outbound clients. Reader-only hosts never advertise an empty service, direct `Targets` keep app-only local catalog verification, and authority hosts cannot replace their store-backed Registry source with a participant source. Explicit participation remains idempotent.
- **Vetted dependencies while retaining `net8.0`** (#630, [ADR 0052](docs/decisions/0052-net8-compatible-package-lines.md)): Microsoft.Extensions runtime packages move to the supported 10.0.15 line and HybridCache, Compliance, HTTP resilience and fake-time testing to 10.11.0. ASP.NET Core/EF Core and SQLite stay on compatible 8.0.34, and repository-only Roslynator advances to 5.0.1. Microsoft 11.x and OpenTelemetry 1.21 remain deferred while they warn that their `net8.0` dependency graph is unsupported; MCP 2.4 and SourceLink 11 likewise remain on verified versions. No package target-framework, runtime support promise, wire contract or security policy is relaxed. Background-service tests now observe fake timer registration before advancing time, and SQLite functional tests stop hosts before deleting their databases.
- **Source-aligned test ownership** (#585): foundation tests now live in `tests/Core/Kaleido.UnitTests`, and the non-web console host suite is `tests/Composed/Hosts/Kaleido.Hosting.FunctionalTests`. Existing test behavior is unchanged; solution entries and dependent test references follow the moved projects.
- **A policy a host does not define hides what names it** (#553): when a host filters a registry for its
  caller (MCP, the control registry), a capability whose authorization names a policy the host does not
  define is treated as not allowed, and the policy is logged once at Warning; it no longer fails the whole
  read.
- **A host reading the central registry hydrates availability and capabilities separately** (#553,
  #581), with conditional ETags at the interval the registry names. MCP and lookups read the same
  in-host view; no downstream registry snapshots or per-client TTL remain.
- **The 1.0 runtime support window is stated** (#528, ADR 0035): the packages stay on `net8.0`; Kaleido supports a
  runtime while Microsoft does (.NET 8 and 9 end on 10 November 2026), and services override the 8.x dependencies
  to patched versions (VERSIONING, SUPPORT, README).
- **One controllable clock** (#460): leases, idempotency retention, the event relay's retries,
  timeouts and circuit break, the registry caches' TTLs and the MCP lookup states' lifetime read the
  injected `TimeProvider`. `AddKaleido()` registers `TimeProvider.System` with `TryAdd`, so a host can
  register its own first. Recorded timestamps (`CreatedUtc`, `OccurredOn`) keep the wall clock: the
  clock is a dependency only where Kaleido's behavior depends on the time. KAL0021 reports a
  wall-clock read in `src/` that is compared or used in date arithmetic (#501).
- **The Kaleido clients are built by the container** (#498, #581): `AddHttpClients()` creates one
  named gateway HTTP client and shared resilience/credential pipeline. The neutral factories resolve
  service names and optional versions from the hydrated registry; keyed Process/Queryable injection
  uses the service name (`[FromKeyedServices("radiology")]`). No per-client address, health check or
  registry snapshot remains. KAL0006 accepts keyed resolution when the key is known only at runtime.
- **The MCP server reports the host's version** (#463): `KaleidoMcpOptions.ServerVersion` is optional;
  left unset, the initialize response carries the host application's version (the entry assembly's
  informational version without its `+commit` suffix, else its assembly version) instead of a fixed
  `1.0.0`. A version the host sets is reported as given; raise it when the tools or instructions a
  client sees change meaningfully.
- **The core shapes on the wire are named as wire contracts** (#448, ADR 0017 amendment):
  `InformationRequest`, `ProcessMessage`, `KaleidoCaller`, the Process state enums,
  `AuthorizationMetadata`, `FilterOperator`/`MatchMode` and `QueryResult<T>` travel as they are and
  change additively only after 1.0; snapshot tests fix their JSON. The behavior
  `Kaleido.Platform` retains (header sanitizing and `ToApiBody()`) is recorded in ADR 0039; the
  old snapshot-store seam from ADR 0017 is gone (#581).
- **The full samples live in their own repositories** (#95):
  [Kaleido-Samples-PriorAuth](https://github.com/no1ross/Kaleido-Samples-PriorAuth) and
  [Kaleido-Samples-ECommerce](https://github.com/no1ross/Kaleido-Samples-ECommerce), consuming the
  preview packages. Here, the consumer guide's compiled examples ([`docs/guide`](docs/guide/README.md))
  are the task-focused examples, and the repository has no `samples/` folder: the SQLite starter
  sample was removed. Database files were removed from the repository's history.
- **The repository builds with the .NET 10 SDK and C# 14** (#578, after the .NET 9 SDK of #424); the
  tests run per project (`tools/test/Run-Tests.ps1`), and `dotnet test` runs them on Microsoft.Testing.Platform.
  The packages still target `net8.0`.

### Fixed
- **Central Registry revision ordering** (#645): a stale in-flight build cannot commit capability, status, availability or combined revisions over a newer HybridCache generation.
- **Unauthenticated authority mapping** (#566): central HTTP authority hosts refuse `AuthorizationMode.None` outside Development; explicitly unauthenticated test hosts declare Development, while Production JWT hosts retain caller authorization.
- **SQLite service stores with local concurrent writers** (#558): configure file-backed WAL on first use even for an existing rollback-journal file, bound the default SQLite busy and EF command wait to 10 seconds without retrying Process handlers, and retain a named `Mode=Memory;Cache=Shared` database across scopes only for its host lifetime. Preserve explicit `AddSqliteProviders(connectionName)` and per-store registrations, the separate authoritative Registry database and deliberate schema migration; no SQLite network-share or multi-node production guarantee is added.
- **Central Registry participant shutdown** (#650): a canceled best-effort deregistration no longer fails host shutdown. Integration coverage also proves that a live publisher re-registers after the authority forgets its instance, using the separate central HTTP host and the composed hosting entry points; local-only hosts still do not join the authority.
- **Truthful V1 input shapes and bounds** (#647): reject a text input bound to an array declaration rather than treating `string` as `IEnumerable<char>`; reject single-sided exclusive decimal limits that cannot accept any value. Tests cover the published rules, not an execution-time compatibility workaround.
- **Nullable enum Registry V1 choices** (#648, #647): enum fields and nested enum array/map values that permit null now publish an explicit `null` choice alongside their named enum values. Omitted or explicitly null Process inputs remain valid; non-nullable enums still reject null, and general allowed/denied-choice validation is unchanged.
- **Process HTTP keyed in-progress retry** (#627): only the named Process client retries a keyed POST answered `409` with `Retry-After`, waiting for the server's delay and reusing its original key within the configured attempt budget. Other conflicts, key-reuse `422`, unrelated/unkeyed writes and requests marked `NoRetry` are not retried; safe-read behavior stays in the shared HTTP pipeline.
- **Service-name keyed client injection** (#627): `AddProcessHttpClient()` and `AddQueryableHttpClient()` again register scoped `IKaleidoProcessorClient` and `IKaleidoQueryableClient` under arbitrary validated service-name keys, alongside their current/pinned version factories. The shared client gateway continues to own only safe-read resilience and key validation, not capability routing.
- **Release and CI integrity** (#526):
  - a release refuses a commit that is not on master, or whose Build workflow (the full gate) has not passed on
    master, before anything is built or published; RELEASING recommends a `v*` tag ruleset;
  - the coverage floor compares the exact counts (94.96% no longer passes 95% by rounding);
  - only master and `v*` tags build the public version (`publicReleaseRefSpec`); other branches carry the commit;
  - the symbols packages are attested too;
  - dependency review allows only permissive licenses (it denied only AGPL).
- **Documentation drift before 1.0** (#527):
  - `IKaleidoEventRedactor` names `AddEventRedaction` (ADR 0025) for event payloads, not the host's log policy;
  - the information-step payload example includes `exchangeId`;
  - the step fields in the Http README no longer list `version` (ADR 0029);
  - the analyzer counts and each test rule's scope are stated as they are (KAL1010 applies in every test project);
  - The former IKaleidoTransactions and `IKaleidoOutboxStore` say what an outbox on another database means: a failed commit
    still relays the transition's events.
- **`SqliteTelemetry` holds constants only** (#525): its `ActivitySource`, `Meter` and failure counters moved into
  the SQLite context store, as the telemetry conventions require. The names are unchanged.
- **MCP: information steps are confirmed like any step** (#516): with `RequireConfirmation` on, an information
  step declared `RequiresConfirmation` was submitted without asking (agent answers, MRTR forms and session forms
  all skipped the confirmation). Its answers are now confirmed in the same form before they are submitted;
  a client without forms is refused with `mcp_confirmation_required`. Both switches stay opt-in.
- **MCP: a process is no longer called complete when the caller sees no next step** (#516): `next.note` says
  "No further steps here.", or "No step here is available to you (pro_not_permitted)" when the remaining
  steps are not the caller's to run.
- **Query input the query cannot use is a 400, never a 500 or a silent Or** (#519):
  - an enum value that names no member (an unknown name, or any number: `Enum.Parse` accepted both) is
    `qry_invalid_filter_value`; a `[Flags]` enum value may combine members;
  - a number the field's type cannot hold (`300` for a `byte`) is `qry_invalid_filter_value` (it was a 500);
  - a number is read as the field's own type: `uint` and `ulong` fields take their whole range (they were
    read as `int`/`long`, and a value beyond that was a 500);
  - an undefined logical operator (`"999"`) is refused (it was read as Or), and an undefined sort direction
    (it was a 500), at the transport and again in the runtime;
  - in memory, case-insensitive matching uses the invariant culture on both sides, so `"INFO"` matches
    `"info"` under `tr-TR` too; database providers keep `ToLower()` (EF Core's translation is unchanged).
- **Query validation messages no longer echo what the caller sent** (#520). A refused filter value, filter
  operator, logical operator or sort direction was interpolated into the message, which is logged at
  Warning and returned in the 400 body; a filter value may be a member's name or identifier. The
  messages now name the field and what was expected (the type, or the accepted values), and keep their
  codes.
- **HTTP edges** (#521):
  - `POST /{service}/{version}/processes/execute` binds its body with Kaleido's own JSON rules, like the per-step
    routes: a malformed body gets Kaleido's 400 with an error body (not the host's page or a bare 400),
    and a host's `HttpJsonOptions` naming no longer rewrites the endpoint's request contract.
  - `Kaleido:BaseUrl` must be an absolute `http`/`https` gateway URL; it fails at startup with
    `httpclient_missing_base_url` or `httpclient_invalid_options`, instead of a raw `UriFormatException`.
- **Idempotency keys: an unambiguous scope, random keys for callers without an identity, the process id on a replay** (#514):
  - The scope is the tuple {service, identity kind, identity, key}, length-framed and hashed (`v1:` +
    SHA-256), so a separator in a name or a key can no longer join two callers' keys (`alice` +
    `tenant:K` and `alice:tenant` + `K` were one admission). **Stored format change:** records admitted in
    the earlier `service:caller:key` format no longer match; they expire by their retention.
  - A caller without an identity shares one key space: its key must be random, and one shorter than 16
    characters is refused with 400 `pro_invalid_idempotency_key` (a GUID qualifies).
  - A replay sets `X-Kaleido-Process-Id` from the stored answer, as the first answer did.
  - A conflict after the handler ran keeps the key as outcome unknown (#537); only refusals before
    anything ran release it.
- **A caller without a name is authenticated all the same** (#515). Authorization read authentication from
  the caller's display name, so a subject-only or client-credentials token got no roles and counted as
  anonymous in discovery, generic execute and the typed-route checks. The transport now carries the
  principal's `Identity.IsAuthenticated` as `KaleidoCorrelationContext.CallerIsAuthenticated` (new), roles are
  read for any authenticated principal, and authorization uses the flag.
- **The SQLite context store keeps a hand-off's target, recovers from a rolled-back transition, and tells a duplicate process apart without reading the error message** (#513):
  - The target is in its own `ProcessContexts.TargetProcessorName` column, so a hand-off (no required step) keeps it across a reload; `ProcessRequiredSteps.ProcessorName` is removed. **Schema change:** recreate a development `*-process.db`.
  - A rolled-back transition no longer leaves the `DbContext` tracking the process at the version it was not saved at, so the next save in the same scope is not a phantom 409.
  - A new process's row is inserted on its own: a primary-key violation there is a concurrent creation (409); any other constraint failure is a store failure (it was a 409 whenever the message named the table).
- **A step handler's or query source's scope is disposed asynchronously** (#523): a scoped dependency
  that implements only `IAsyncDisposable` (an async client, a pooled context) made the synchronous
  disposal throw after the handler or source had run. It is now disposed on success, failure and
  cancellation; synchronous disposables are disposed as before.
- **KAL2006 and KAL2004 judge Kaleido's symbols, not names** (#465): KAL2006 only reports a call that
  binds to Kaleido's `AddKaleido`, and only counts an assignment to the real
  `KaleidoServiceOptions.Assemblies`, so a method of yours named `AddKaleido` is no longer flagged.
  KAL2004 only judges the `ExecuteAsync` that implements Kaleido's `IProcessStepHandler` (including
  an explicit implementation), not any interface of that name.
- **MCP hosts in one process no longer share translated tools** (#464): the tool catalogs were cached
  in one process-wide dictionary, keyed by a few settings, and cleared entirely at 256 entries. Each
  `AddMcp()` registration now owns its cache, bounded at 256 registry revisions and dropping the least
  recently used one at a time; a registry without a revision is translated every time.
- **The MCP guided-lookup state is protected** (#452): with MRTR, the search results, process and
  arguments the client carries between the lookup's forms were readable Base64 that the adapter then
  trusted to fill the step's inputs. They are now encrypted and signed with ASP.NET Data Protection,
  bound to the caller and valid for 30 minutes; a changed, forged, oversized, expired or another
  caller's state is refused with `mcp_invalid_arguments` and nothing runs. Hosts with several
  instances share a Data Protection key ring: the deployment guide shows the setup, a host without key
  storage is warned at startup (outside Development), and a form answered on an instance without its
  key is logged at Warning with the fix and counted in `kaleido.mcp.lookup_states_refused`
  (reason `unknown_key`); the user is told to search again.
- **The guide's MCP and handoff examples work as written** (#450): the getting-started MCP recipe
  had no call-credential registration, so `AddMcp()` refused to start; it now calls
  `ForwardCallerToken()` and is hosted end to end by a Guide test (tools listed, a tool called). The
  handoff example only returned `HandOff("returns")`, which starts nothing in the target service; its
  handler now opens the return there through a Kaleido client, and a two-service test reads the
  target process under the same id and runs its next step. The MCP README's opening recipe is
  complete (assemblies, authentication).
- **MCP retries and step tool hints** (#440): every non-repeatable step tool advertised
  `idempotentHint: true`, also an initial step, which called again without a `processId` starts
  another process; and an agent's own re-call got a new `Idempotency-Key`. Only a non-repeatable step
  continuing a process is now idempotent, and the adapter derives one key per logical call (same
  non-repeatable step, inputs and process; same answers to one information request), so the repeat
  gets the stored answer. **Breaking:** `IKaleidoProcessorClient.ExecuteAsync` and
  the by-name `ExecuteStepAsync` take an `idempotencyKey` (`null` for a new key per call), so a caller
  can make its own retries safe.
- **KAL2021 covers delegated sources' results** (#454): a delegated source's `TResult` (published in
  the registry, often not its query context) was never checked for descriptions; undescribed
  properties are now reported like those of step results and view outputs.
- **Bounded processor metric dimensions** (#453): `kaleido.processor.executions` and the
  submitted-step-count histogram were tagged with `kaleido.calling.processor`, a value from the
  `X-Kaleido-Calling-Processor` request header, so each distinct value created a new time series.
  **Telemetry change:** the tag is removed from metrics; it stays on spans, logs and events.
- **Direct publication never publishes a rolled-back transition's event** (#451): with
  `AddDirectPublication()`, an event added to a transition whose commit failed stayed pending and
  was published by the next commit in the same request (e.g. after the failure save). A transition
  that does not commit now discards its event.
- **Collection and dictionary metadata** (#446): an enumerable's item type is the `T` of the
  `IEnumerable<T>` it implements (it was the first generic argument: `Dictionary<string,int>` was
  published as an array of strings, a subclass of `List<T>` as an array of objects). A dictionary
  with string keys is now `"object"` with its value type as `ItemType` (MCP: `additionalProperties`);
  **breaking:** a dictionary with any other key type fails registration (`unsupported_data_type`).
- **One error mapping for both Kaleido clients** (#444): the queryable client let a `JsonException`
  escape for a 400 whose body was not JSON (a proxy's HTML page), and both clients read the service's
  error codes only for 400 (and 409): a 403, 404 or 422 lost them. Every non-success answer is now a
  `KaleidoHttpClientException` with the service's errors when it sent any (409 `httpclient_conflict`,
  400 `httpclient_validation_failed`, otherwise `httpclient_request_failed`).
- **Error bodies keep Kaleido's wire format** (#443): the exception handler serialized
  `{"errors":[{"code","message"}]}` with the host's `HttpJsonOptions`, so a host with another naming
  policy (e.g. PascalCase) changed the published error contract; it now uses `KaleidoJsonOptions`.
- **Calls made by step handlers and query sources go out for the caller** (#428): a handler's or a
  source's call to another service was the service's own call (its credential, `ServiceOwn`), because
  their DI scope did not get the request's inbound caller. Steps that need a user behind the call
  (an on-behalf-of policy) refused every such call, and an anonymous caller reached the downstream with
  the service's credential. Both scopes now carry the caller, as they carry the correlation (ADR 0022).
- The PriorAuth UI sends an `Idempotency-Key` with every execute call, reuses it on its own retries and for a double submit, and reloads the state when an earlier attempt's outcome is unknown (#396).
- Query sources and views see the request's correlation (the caller, request id and process id):
  their DI scope started empty, so a source could not filter by caller and a delegated source did not
  forward the request's ids (#413).
- Analyzer packaging and rules, cancellation finalization, SQLite provider, sample handoff authorization,
  client registry cache (#382).

## [1.0.0] - planned

1.0 is the contract freeze ([#241](https://github.com/no1ross/Kaleido/issues/241)): from 1.0 a breaking
change to the public API, the HTTP wire contracts, the error codes or the telemetry names needs a new
major version. Before 1.0.0 is tagged:
- the intentional public API and its compatibility baseline are recorded (#313);
- the remaining pre-1.0 work items of [#284](https://github.com/no1ross/Kaleido/issues/284) are
  resolved or deferred by decision;
- the nuget.org publisher is set up (trusted publishing policy and `NUGET_USER`, [RELEASING.md](docs/RELEASING.md#owner-setup-once-before-the-first-tag); the workflow is in place, #432);
- this section is replaced by the release's entry, listing the changes since the last preview.

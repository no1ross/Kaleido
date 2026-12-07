# Processed project dependencies

The graph below states the direct project references in the current #585 solution. An arrow points **from a project to a project it references**; direct owner dependencies remain when they define a published contract or an intentional package bundle:

```text
Kaleido.Contracts (no runtime project dependencies; Registry V1 data definitions)
Kaleido.Registry ──► Kaleido (Core), Kaleido.Contracts (V1 descriptions)
Kaleido.Eventing ──► Kaleido
Kaleido.Process ──► Kaleido, Kaleido.Eventing, Kaleido.Registry
Kaleido.Process.Client ──► Kaleido.Process (neutral outbound contracts; no transport or Registry client)
Kaleido.Queryable ──► Kaleido, Kaleido.Eventing, Kaleido.Registry
Kaleido.Queryable.Client ──► Kaleido.Queryable (neutral request/result contracts; no transport)
Kaleido.Process.Server ──► Kaleido.Process, Kaleido
Kaleido.Server ──► Kaleido
Kaleido.Registry.Server ──► Kaleido.Registry, Kaleido.Server
Kaleido.Registry.Client ──► Kaleido.Registry
Kaleido.Http (shared HTTP JSON/headers/errors; no project references)
Kaleido.DirectTargets (approved service/version origins; no protocol choice) ──► Kaleido
Kaleido.Http.Client (common named-client/caller pipeline) ──► Kaleido, Kaleido.Http, Kaleido.DirectTargets
Kaleido.Http.Server ──► Kaleido.Server, Kaleido.Http
Kaleido.Grpc (non-packable shared gRPC routing/correlation metadata keys; no capability proto)
Kaleido.Grpc.Client (non-packable service/caller gRPC credential boundary) ──► Kaleido
Kaleido.Process.Grpc.Wire (non-packable capability-owned execution/state protobuf)
Kaleido.Process.Grpc (non-packable V1 mapper and binding contributor) ──► Kaleido.Process, Kaleido.Registry, Kaleido.Process.Grpc.Wire
Kaleido.Process.Grpc.Server (non-packable execute/state/idempotency adapter) ──► Kaleido.Process, Kaleido.Process.Server, Kaleido.Process.Grpc, Kaleido.Process.Grpc.Wire, Kaleido.Server
Kaleido.Process.Grpc.Client (non-packable pinned outbound adapter) ──► Kaleido.Process.Client, Kaleido.Process.Grpc, Kaleido.Process.Grpc.Wire, Kaleido.Registry.Client, Kaleido.Registry.Grpc.Client, Kaleido.Grpc.Client, Kaleido.Grpc, Kaleido.DirectTargets
Kaleido.Queryable.Json (optional JSON scalar conversion for JSON-bearing adapters) ──► Kaleido.Queryable
Kaleido.Queryable.Grpc.Wire (non-packable capability-owned query proto)
Kaleido.Queryable.Grpc (non-packable binding contributor) ──► Kaleido.Queryable, Kaleido.Registry, Kaleido.Queryable.Grpc.Wire
Kaleido.Queryable.Grpc.Server (non-packable source/view adapter) ──► Kaleido.Queryable, Kaleido.Queryable.Grpc, Kaleido.Queryable.Grpc.Wire, Kaleido.Queryable.Json, Kaleido.Server
Kaleido.Queryable.Grpc.Client (non-packable pinned outbound adapter) ──► Kaleido.Queryable.Client, Kaleido.Queryable.Grpc.Wire, Kaleido.Registry.Client, Kaleido.Registry.Grpc.Client, Kaleido.Grpc.Client, Kaleido.Grpc, Kaleido.DirectTargets
Kaleido.Registry.Grpc (non-packable typed V1 proto/mapper) ──► Kaleido.Contracts, Kaleido
Kaleido.Registry.Grpc.Server (non-packable policy-gated local read and logical gRPC route contributor) ──► Kaleido.Registry, Kaleido.Registry.Grpc
Kaleido.Registry.Grpc.Client (non-packable configured direct and optional central participation) ──► Kaleido.Registry.Grpc, Kaleido.Registry.Client, Kaleido.DirectTargets, Kaleido.Grpc.Client
Kaleido.Registry.Control.Grpc.Server (non-packable app-policy authority listener and publication validator) ──► Kaleido.Registry.Server, Kaleido.Registry.Grpc
Kaleido.Process.Http ──► Kaleido.Process, Kaleido.Registry, Kaleido.Http
Kaleido.Process.Http.Server ──► Kaleido.Process.Server, Kaleido.Process.Http, Kaleido.Http.Server
Kaleido.Process.Http.Client ──► Kaleido.Process.Client, Kaleido.Process.Http, Kaleido.Registry.Client, Kaleido.Http.Client
Kaleido.Queryable.Http ──► Kaleido.Queryable, Kaleido.Http
Kaleido.Queryable.Http.Server ──► Kaleido.Queryable.Http, Kaleido.Queryable.Json, Kaleido.Http.Server
Kaleido.Queryable.Http.Client ──► Kaleido.Queryable.Client, Kaleido.Queryable.Http, Kaleido.Registry.Client, Kaleido.Http.Client
Kaleido.Registry.Http (fixed Registry URL contract; no project references)
Kaleido.Registry.Http.Server ──► Kaleido.Registry, Kaleido.Registry.Http, Kaleido.Http.Server (local V1 read)
Kaleido.Registry.Control.Http.Server ──► Kaleido.Registry.Server, Kaleido.Registry.Http, Kaleido.Http.Server, Kaleido.Hosting.Http (V1 authority listener and HTTP publication validator)
Kaleido.Registry.Http.Client ──► Kaleido.Registry.Client, Kaleido.Registry.Http, Kaleido.Http.Client
Kaleido.Hosting ──► Kaleido.Server, Kaleido.Eventing, Kaleido.Process, Kaleido.Queryable, Kaleido
Kaleido.Hosting.Http ──► Kaleido.Hosting, Kaleido.Process.Http.Server, Kaleido.Queryable.Http.Server, Kaleido.Registry.Http.Server (service-local composition)
Kaleido.Clients ──► Kaleido.Process.Client, Kaleido.Queryable.Client, Kaleido.Registry.Client (neutral contract bundle)
Kaleido.Clients.Http ──► Kaleido.Clients, Kaleido.Process.Http.Client, Kaleido.Queryable.Http.Client, Kaleido.Registry.Http.Client (direct targets by default; optional central gateway)
Kaleido.Provider ──► Kaleido.Process.Server, Kaleido.Process, Kaleido.Eventing, Kaleido (store-contract dependency bundle)
Kaleido.Provider.InMemory ──► Kaleido.Provider (explicit in-memory implementations/registration)
Kaleido.Provider.SQLite ──► Kaleido.Provider, Kaleido.Registry.Server (one SQLite provider for all four stores)
Kaleido.Observability.OpenTelemetry ──► Kaleido, Kaleido.Eventing, Kaleido.Process, Kaleido.Queryable (opt-in SDK/export)
Kaleido.Mcp ──► Kaleido.Http.Server, Kaleido.Registry.Http.Client, Kaleido.Process.Http.Client, Kaleido.Queryable.Http.Client
```

The #560 gRPC step now includes a policy-gated local Registry V1 gRPC read and a configured direct gRPC resolver for approved service/version origins; the host supplies an app-authenticated gRPC channel factory, and a gRPC client never switches to HTTP. These gRPC packages remain non-packable until full client/server parity. The central Registry gRPC listener now exposes typed app-policy control/read RPCs and its gRPC-only client supports explicit gateway registration and opt-in neutral participation; caller-filtered central discovery and complete credential/correlation parity are still pending. Queryable and Process now each own their typed protobuf services and explicit gRPC servers/clients over the neutral runtimes, while VIP/router configuration is still deployment-owned and out of scope. The Registry proto belongs to `Kaleido.Registry.Grpc`; generic `Kaleido.Grpc` owns shared metadata names only. The optional `Kaleido.Queryable.Json` helper is used only by JSON-bearing HTTP/gRPC adapters, never by the neutral Queryable runtime or an unrelated server. The neutral local Registry composes logical routes independently from service definitions; a managed router's service/version-to-VIP map must come from deployment configuration, not a service instance.

`Kaleido.Http` owns only shared HTTP wire mechanics; its source project no longer references Platform, Process, Queryable or Registry. Generic `Kaleido.Http.Server` owns ASP.NET body binding, filters, correlation, exception mapping and authorization; it depends only on neutral Server and shared Http (plus transitive Core), not Platform, capability runtimes or the central Registry. Queryable HTTP request envelopes, body conversion and versioned URL helpers now build in `Kaleido.Queryable.Http` without ASP.NET or central Registry. `Kaleido.Queryable.Http.Server` adapts those bodies to locally registered Queryable sources/views over ASP.NET; neither it nor generic Http.Server has a central Registry project reference or requires central participation to serve local routes. `Kaleido.Process.Http` and `Kaleido.Registry.Http` build versioned/fixed URL contracts; `Kaleido.Process.Http.Server` adapts local Process execution/state, authorization and HTTP-owned idempotency over neutral Process.Server admission without central Registry participation. `Kaleido.Process.Client` now owns only transport-neutral outbound invocation/factory contracts over generic Process; `Kaleido.Process.Http.Client` now owns published Process binding selection from the explicitly hydrated central view or a known target version's local Registry, neutral-to-HTTP conversion, caller/per-hop header stamping and Process-only keyed transient POST or in-progress `409` with `Retry-After` retries (#622/#627); the neutral client remains independent of it. `Kaleido.Process.Server` owns transport-neutral idempotency admission/replay and references generic Process and foundation, never HTTP. `Kaleido` must not reference either capability or Eventing. Eventing provides generic envelopes, outbox/writer/relay/redaction seams and does not reference Process or Queryable; each capability owns its own payloads, stable discriminators and typed dispatch registration. Both capabilities reference foundation for identity/CLR metadata/authorization declarations and the Core-only Registry contracts for portable Process/Queryable publication; neither depends on the central authority or participant client. HTTP capability adapters contribute only callable binding data, and shared `Kaleido.Http.Client` has no dynamic Process/Queryable route-selection implementation. The temporary Registry.Next shell was removed by owner decision (#586, superseding #595). The Eventing placement and its compatibility `<RootNamespace>Kaleido</RootNamespace>` are **temporary shallow-extraction choices**, not the final package design (#592). Moving a single Eventing assembly above Process and Queryable without moving its generic contracts would create a cycle; revisit that design in #592 rather than introducing one now.

Foundation owns no store choice, contributor or in-memory default. `Kaleido.Provider` bundles the lower store-contract dependencies; `Kaleido.Provider.InMemory` implements Process state, Process.Server idempotency and Eventing outbox as explicit singleton choices (#559). The SQLite package implements the same stores durably and Registry.Server's separate store (#623). Different providers for one store conflict in either registration order (ADR 0049); no lower capability references a provider. Hosting checks **presence** of required registrations, not implementation technology (#597). These owners reference lower projects; foundation references none of them. Cross-assembly internal seams use `.csproj` `<InternalsVisibleTo>` items, and project-wide usings use `.csproj` `<Using>` items.

The language-neutral V1 data definitions live in `Kaleido.Contracts`; the behaviorful Registry project composes and validates the service-local effective V1 definitions at startup. Process and Queryable each contribute and consume their own portion of the same V1 graph, retaining CLR types only for execution. Installed HTTP bindings belong to the HTTP adapter and do not create a Registry.Client → Registry.Http.Server edge. The old public Registry DTOs were deleted at the start of #647, so higher-layer packages remain intentionally broken until their owner migrations. `Kaleido.Hosting.Http` uses its existing adapter references transitively rather than duplicating lower wire-package edges. `Kaleido.Clients` names only neutral outbound contracts; `.Clients.Http` must directly depend on each HTTP adapter because those adapters are not dependencies of neutral client contracts. Service HTTP hosting chooses local routes and publishes its cached V1 `ServiceDefinition` without starting or referencing the central authority. The retained authority listener now sits in `Kaleido.Registry.Control.Http.Server`, not the local listener; it now builds and tests against V1 independently of the peer listener (ADRs 0053 and 0054). A direct client reads only the explicitly configured service/version at its trusted BaseUrl origin, with a host-wide ETag cache and nonblocking warmup; central opt-in still hydrates one complete authority view and routes through its single gateway using service/version headers. Registry.Server owns transport-neutral identity, leases and storage while installed adapters validate publication paths and supply transport defaults ([ADR 0056](../decisions/0056-service-local-registry-and-direct-targets.md), #644). The authority remains in-repo until #642; MCP remains explicitly central-dependent for caller-filtered discovery and builds tools directly from Registry V1 definitions.

## Build-time boundary enforcement

The retired Platform and mixed Client packages no longer form dependency edges. `Kaleido.Mcp` directly references the shared HTTP server and Registry/Process/Queryable HTTP clients; their neutral contracts and shared outbound pipeline arrive transitively. Actual `ProjectReference` declarations remain authoritative for direct references. The former assembly tests were replaced under #591 by source diagnostics KAL0023 (resolved symbol dependencies scoped to the owning Core, Process, Queryable, Eventing, Registry, Server and shared HTTP assemblies) and KAL0024 (Core HTTP wire contract declarations). The analyzer runs as an error in each `src/` project build through `src/Directory.Build.props`; it does not inspect unused project references or ban valid Registry declarations in Core or Eventing's own JSON format. See [analyzer rules](../ANALYZERS.md#source-rules--kal0xxx).

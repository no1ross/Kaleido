# Processed project dependencies

An arrow points **from a project to the project it directly references** in the current #585 solution. The project files remain authoritative when an owner is processed further.

```text
Kaleido.Contracts (no runtime project references; Registry V1 data definitions)
Kaleido (foundation; no higher-layer project references)
Kaleido.Eventing ──► Kaleido
Kaleido.Registry ──► Kaleido, Kaleido.Contracts
Kaleido.Process ──► Kaleido, Kaleido.Eventing, Kaleido.Registry
Kaleido.Queryable ──► Kaleido, Kaleido.Eventing, Kaleido.Registry
Kaleido.Process.Server ──► Kaleido.Process, Kaleido
Kaleido.Registry.Server ──► Kaleido.Registry, Kaleido.Server
Kaleido.Server ──► Kaleido
Kaleido.DirectTargets ──► Kaleido
Kaleido.Http (shared JSON, headers and error wire; no project references)
Kaleido.Http.Server ──► Kaleido.Server, Kaleido.Http
Kaleido.Http.Client ──► Kaleido, Kaleido.DirectTargets, Kaleido.Http
Kaleido.Process.Http ──► Kaleido.Process, Kaleido.Registry, Kaleido.Http
Kaleido.Process.Hosting ──► Kaleido.Process.Server, Kaleido.Process.Http, Kaleido.Http.Server
Kaleido.Process.Client ──► Kaleido.Process, Kaleido.Process.Http, Kaleido.Registry.Client, Kaleido.Http.Client
Kaleido.Queryable.Http ──► Kaleido.Queryable, Kaleido.Http
Kaleido.Queryable.Json ──► Kaleido.Queryable
Kaleido.Queryable.Hosting ──► Kaleido.Queryable.Http, Kaleido.Queryable.Json, Kaleido.Http.Server
Kaleido.Queryable.Client ──► Kaleido.Queryable, Kaleido.Queryable.Http, Kaleido.Registry.Client, Kaleido.Http.Client
Kaleido.Registry.Http (fixed Registry URL/header contracts; no project references)
Kaleido.Registry.Client ──► Kaleido.Registry, Kaleido.Registry.Http, Kaleido.Http.Client
Kaleido.Registry.Hosting ──► Kaleido.Registry, Kaleido.Registry.Server, Kaleido.Registry.Http, Kaleido.Http.Server
Kaleido.Hosting ──► Kaleido, Kaleido.Server, Kaleido.Eventing, Kaleido.Process, Kaleido.Queryable
Kaleido.Hosting.AspNet ──► Kaleido.Hosting, Kaleido.Process.Hosting, Kaleido.Queryable.Hosting, Kaleido.Registry.Hosting
Kaleido.Clients ──► Kaleido.Process.Client, Kaleido.Queryable.Client, Kaleido.Registry.Client
Kaleido.Provider ──► Kaleido, Kaleido.Process, Kaleido.Process.Server, Kaleido.Eventing
Kaleido.Provider.InMemory ──► Kaleido.Provider
Kaleido.Provider.SQLite ──► Kaleido.Provider, Kaleido.Registry.Server
Kaleido.Observability.OpenTelemetry ──► Kaleido, Kaleido.Eventing, Kaleido.Process, Kaleido.Queryable
Kaleido.Mcp ──► Kaleido.Http.Server, Kaleido.Registry.Client, Kaleido.Process.Client, Kaleido.Queryable.Client
```

The HTTP-only Registry V1 contract in `Kaleido.Contracts` contains service and capability definitions with `{ operation, method, path }` bindings, but no transport routes, service VIP or instance address. `Kaleido.Registry` composes a service-local snapshot from the effective Process/Queryable definitions and installed HTTP bindings. `Kaleido.Registry.Server` owns central authority state, leases and rolling-build availability, while `Kaleido.Registry.Hosting` adapts both the service-local reader and the separately configured authority to ASP.NET. Neither local mapping nor neutral `Kaleido.Hosting.AddCapabilities()` starts authority participation or chooses a store. `Kaleido.Hosting.AspNet.AddHosting()` explicitly selects the capability-service role; `Kaleido.Registry.Hosting.AddCentralRegistry()` selects the authority role. A shared internal role marker makes one `MapKaleido()` map only the selected role and refuses mixed composition. Direct owner mapping remains available without registering a composed role.

Each outbound capability `*.Client` assembly now contains both its neutral public contracts and HTTP implementation; it depends on `Kaleido.Registry.Client` for verified published bindings and on the shared `Kaleido.Http.Client` pipeline for named HTTP calls, caller credentials and safe reads. `Kaleido.Clients.AddClients()` bundles those registrations without installing a provider, ASP.NET server or central authority. Direct calls use only explicitly configured `(serviceName, serviceVersion, origin)` destinations: at startup an app-only local Registry read validates and caches each target's service/version and safe paths. A central participant is separately opted in with `AddRegistryHttpParticipation()`; clients then use its already-hydrated unfiltered view and configured gateway without falling back to direct targets on an outage. Caller-facing Registry discovery remains filtered and execution endpoints still authorize callers.

`Kaleido.Http` owns generic HTTP wire mechanics without capability or ASP.NET references. `Kaleido.Http.Server` owns shared ASP.NET filters, authorization and correlation without a Registry authority or runtime dependency; Process and Queryable hosting projects adapt their neutral runtimes rather than reimplementing them. `Kaleido.Process.Server` retains neutral idempotency admission and opaque replay. The provider packages implement store contracts without being selected implicitly; `Kaleido.Provider.SQLite` owns the same scoped EF transaction for Process state and Eventing outbox and implements the separate Registry store. No provider is referenced by a lower capability. `Kaleido.Observability.OpenTelemetry` wires the SDK to the emitting owners and exports through OTLP HTTP/protobuf only. A future transport would require its own reviewed ownership and contracts rather than reviving removed gRPC projects.

## Build-time boundary enforcement

The retired Platform, mixed Client and gRPC projects have no dependency edges. Cross-assembly internal seams use `.csproj` `<InternalsVisibleTo>` items and project-wide imports use `.csproj` `<Using>` items. Source diagnostics KAL0023 and KAL0024 enforce scoped symbol dependencies and Core HTTP wire declarations as errors in `src/`; they do not inspect unused project references. See [analyzer rules](../ANALYZERS.md#source-rules--kal0xxx) and [implementation boundaries](implementation.md).

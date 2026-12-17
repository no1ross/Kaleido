# Processed project dependencies

An arrow points **from a project to a directly referenced project** in the current #585 solution. The project files remain authoritative when an owner changes.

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
Kaleido.Transport.Contracts (BCL-only request/error/header/path shapes)
Kaleido.Transport.Client ──► Kaleido, Kaleido.Transport.Contracts
Kaleido.Transport.AspNet ──► Kaleido.Server, Kaleido.Transport.Contracts
Kaleido.Process.Hosting ──► Kaleido.Process.Server, Kaleido.Transport.Contracts, Kaleido.Transport.AspNet
Kaleido.Process.Client ──► Kaleido.Process, Kaleido.Transport.Contracts, Kaleido.Registry.Client, Kaleido.Transport.Client
Kaleido.Queryable.Json ──► Kaleido.Queryable
Kaleido.Queryable.Hosting ──► Kaleido.Transport.Contracts, Kaleido.Queryable.Json, Kaleido.Transport.AspNet
Kaleido.Queryable.Client ──► Kaleido.Queryable, Kaleido.Transport.Contracts, Kaleido.Registry.Client, Kaleido.Transport.Client
Kaleido.Registry.Client ──► Kaleido.Registry, Kaleido.Transport.Contracts, Kaleido.Transport.Client
Kaleido.Registry.Hosting ──► Kaleido.Registry, Kaleido.Registry.Server, Kaleido.Transport.Contracts, Kaleido.Transport.AspNet
Kaleido.Registry.Router ──► Kaleido.Registry.Server, Kaleido.Registry.Hosting, Kaleido.Hosting.AspNet, Kaleido.Transport.Contracts, Yarp.ReverseProxy (optional)
Kaleido.Hosting ──► Kaleido, Kaleido.Server, Kaleido.Eventing, Kaleido.Process, Kaleido.Queryable
Kaleido.Hosting.AspNet ──► Kaleido.Hosting, Kaleido.Process.Hosting, Kaleido.Queryable.Hosting, Kaleido.Registry.Hosting, Kaleido.Registry.Client
Kaleido.Clients ──► Kaleido.Process.Client, Kaleido.Queryable.Client, Kaleido.Registry.Client
Kaleido.Provider ──► Kaleido, Kaleido.Process, Kaleido.Process.Server, Kaleido.Eventing
Kaleido.Provider.InMemory ──► Kaleido.Provider
Kaleido.Provider.SQLite ──► Kaleido.Provider, Kaleido.Registry.Server
Kaleido.Provider.MongoDB ──► Kaleido.Provider, Kaleido.Registry.Server
Kaleido.Provider.Redis ──► Kaleido, Kaleido.Registry.Server
Kaleido.Observability.OpenTelemetry ──► Kaleido, Kaleido.Eventing, Kaleido.Process, Kaleido.Queryable
Kaleido.Mcp ──► Kaleido.Transport.AspNet, Kaleido.Registry.Client, Kaleido.Process.Client, Kaleido.Queryable.Client
```

`Kaleido.Transport.Contracts` combines shared JSON/header/error contracts with Process/Queryable request envelopes and fixed Process/Queryable/Registry HTTP paths. It has no capability runtime, `HttpClient` or ASP.NET reference. The effective Process and Queryable V1 definitions remain in their neutral owners; only `*.Hosting` contributes `{ operation, method, path }` bindings when those HTTP endpoints are installed. Queryable's outbound `QueryBody.ToApiBody()` conversion belongs to `Kaleido.Queryable.Client` because it reads the neutral CLR query; the shared JSON request DTOs remain in Contracts. A published binding contains no destination origin or service-version URL prefix ([ADR 0063](../decisions/0063-transport-contracts-and-client-host-infrastructure.md)).

`Kaleido.Transport.Client` combines approved `(serviceName, serviceVersion, origin)` direct targets with the common named outbound HTTP pipeline, credential guard and safe-read resilience. Each capability client selects its own verified published operations from the target's app-only startup-cached Registry document or a BaseUrl-selected central authority view; the generic pipeline does not choose a service, authorize an invocation or retry a possibly-sent unkeyed write. Neither client nor Contracts inherits ASP.NET. `Kaleido.Transport.AspNet` holds only generic inbound filters and host-role registration; Process/Queryable/Registry Hosting packages own their mapped endpoints and destination authorization. Neutral `Kaleido.Hosting.AddCapabilities()` remains usable for console/relay jobs, and `Kaleido.Hosting.AspNet.AddHosting()` versus `Kaleido.Registry.Hosting.AddCentralRegistry()` selects exactly one HTTP host role. Neither entry point chooses a provider or a Kestrel listener; `AddHosting()` starts central participation only for a capability publisher with configured BaseUrl, while `AddCentralRegistry()` hosts the authority without participation.

`Kaleido.Registry.Router` is installed only by combined-authority hosts. Its YARP routes depend on approved host-owned `(service, version, origin)` configuration and the existing unfiltered authority view, not a new Registry V1 destination or an outbound client/participant reference; direct-target and external-router deployments have no YARP dependency. The existing authority-only `AddCentralRegistry()` remains unchanged.

`Kaleido.Process.Server` retains neutral idempotency admission/opaque replay; Process.Hosting owns HTTP replay and Process.Client alone owns keyed POST retries. Providers implement store contracts without implicit selection. `Kaleido.Provider.SQLite` owns the same scoped EF transaction for Process state and Eventing outbox and separately implements the Registry store on a local file. `Kaleido.Provider.MongoDB` owns the corresponding durable replica-set session shared by Process state and Eventing outbox, neutral idempotency fencing and a separately selected authoritative Registry database. The optional `Kaleido.Provider.Redis` backs only the existing Registry HybridCache's derived views through `IDistributedCache`, not the authority store or direct-target verification; no central participant or host role is selected by the provider. No provider is referenced by a lower capability. `Kaleido.Observability.OpenTelemetry` exports through OTLP HTTP/protobuf only.

## Build-time boundary enforcement

The retired Platform, mixed Client, standalone `.Http` and gRPC projects have no dependency edges. Cross-assembly internal seams use `.csproj` `<InternalsVisibleTo>` items and project-wide imports use `.csproj` `<Using>` items. Source diagnostics KAL0023 and KAL0024 enforce scoped symbol dependencies and Core HTTP contract boundaries as errors in `src/`; KAL0023 explicitly keeps Transport.Contracts BCL-only, Transport.Client free of capabilities/ASP.NET and Transport.AspNet free of capability runtimes. These diagnostics do not inspect unused project references; the actual project graph and clean package consumer gate remain necessary. See [analyzer rules](../ANALYZERS.md#source-rules--kal0xxx) and [implementation boundaries](implementation.md).

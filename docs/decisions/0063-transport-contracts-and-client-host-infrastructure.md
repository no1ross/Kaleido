# 0063. Shared transport contracts with separate client and ASP.NET infrastructure

- **Status:** Accepted
- **Date:** 2026-12-12
- **Related:** #661, #659, #585

## Context

ADR 0062 removed gRPC and retained a single HTTP-only service and client path, but six independently packaged `.Http` projects remain: generic JSON/headers/errors, generic outbound `HttpClient` and ASP.NET filters, plus Process, Queryable and Registry HTTP request/route definitions. Hosts and clients share request shapes and fixed paths, but neutral capability runtimes must not parse HTTP JSON, a client-only consumer must not inherit ASP.NET, and a generic transport owner must not depend on Process/Queryable/Registry runtimes.

This record supersedes only ADR 0062's **package placement** decision to retain these `.Http` projects, not its Registry V1, caller authorization, direct-target validation, role isolation or OTLP decisions. It also refines ADR 0041's owner boundaries without rewriting historical records.

## Decision

- `Kaleido.Transport.Contracts` owns the single data-only, ASP.NET-free shared contract for JSON request/error shapes, headers and fixed HTTP path/URL helpers. It has BCL dependencies only. Process and Queryable HTTP request DTOs and Registry URL constants can coexist here because none requires a capability runtime. Shared wire semantics, error codes, header values and serialization remain unchanged. This package does not decide which routes are installed or which service receives a call.
- `Kaleido.Transport.Client` owns the ASP.NET-free `IHttpClientFactory` pipeline, safe-read resilience, correlation/credential guards, options and direct-target origin validation. It combines the former generic HTTP client infrastructure and `Kaleido.DirectTargets` without moving Process/Queryable/Registry binding selection into the generic client.
- `Kaleido.Transport.AspNet` owns only generic ASP.NET endpoint filters, JSON/correlation/authorization infrastructure, explicit shared HTTP registration and the service-versus-authority role marker. It depends on neutral Server and shared Contracts, never a capability/client or central Registry authority. Capability `*.Hosting` packages remain the owners of mapped endpoints and published HTTP Registry bindings; capability `*.Client` packages remain the owners of outbound calls. `Kaleido.Hosting.AspNet` and `Kaleido.Clients` remain explicit top-level bundles, not lower shared infrastructure.
- Process/Queryable HTTP Registry binding contributors move into their respective Hosting packages so a host publishes only operations that it actually maps. Queryable CLR-to-JSON conversion moves to `Kaleido.Queryable.Client` because it depends on a neutral `QueryBody`; the shared DTOs stay in Contracts. The six `.Http` package/project IDs and their mirrored test projects are retired after equivalent tests and public API inventories migrate.

## Alternatives considered

Merely rename six `.Http` assemblies: leaves redundant ownership and packaging seams. Put all common client and server mechanics into one project: forces ASP.NET/server dependencies into outbound-only libraries and obscures credential boundaries. Move shared request DTOs into a capability runtime or into composed `Kaleido.Clients`/`Kaleido.Hosting.AspNet`: contaminates neutral runtimes or reverses the project graph and creates cycles. Duplicate request bodies or fixed URL strings in hosts and clients: permits drift between published routes and outbound calls.

## Consequences

This is an intentional pre-1.0 package/namespace change. Move code with tests and `PublicAPI.Unshipped.txt` inventories, update all references/guide examples/package manifests and retain the consumer-facing HTTP behavior. A new consumer needs the shared contract package transitively, but no client-only package needs ASP.NET and no neutral runtime needs HTTP parsing. Keep the direct app-only Registry hydration, verified service/version and safe paths, caller-scoped credentials, explicit central participation, Process replay and one host role exactly as in ADR 0062. A future transport requires its own reviewed contracts and does not automatically share these HTTP/JSON request DTOs.

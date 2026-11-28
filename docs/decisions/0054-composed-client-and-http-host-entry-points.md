# 0054. Composed packages register lower owners; HTTP service hosting is one call

- **Status:** Accepted
- **Date:** 2026-11-27
- **Related:** #585, #633, #632; supersedes ADR 0050's empty-root rule for hosts that opt into composed HTTP service hosting

## Context

The capability-owned packages expose independent Process, Queryable and Registry clients, HTTP adapters and server registrations. Consumers choosing several clients repeated their HTTP registrations and credential pipeline; hosts choosing Process/Queryable plus HTTP repeated lower registrations and could omit the local catalog. The neutral `AddHosting()` already performed meaningful service authorization/Eventing/Process/Queryable composition but its name did not distinguish registering capabilities from choosing a transport. A central Registry authority is not part of every service host, and there is no transport-neutral Queryable.Server behavior that warrants another package.

## Decision

`Kaleido.Clients` is a transport-free package bundle depending on Process.Client, Queryable.Client and Registry.Client; it has no runtime registration of its own. `Kaleido.Clients.Http` depends on that bundle and the three HTTP client adapters. Its `AddHttpClients(options?)` selects one gateway pipeline and registers their named clients and versioned local-target discovery by default, without starting central participation. `AddRegistryHttpParticipation()` remains an explicit opt-in and selects the hydrated central source in either registration order; an outage does not switch modes. The `.Http.Client` adapters are direct dependencies here because neutral `.Client` contracts do not reference their transports.

The neutral `Kaleido.Hosting` retains its real conditional capability/event registration, default-authorization propagation and required-provider check under the `AddCapabilities()` name. It does not register ASP.NET, a provider, Registry participation or a central authority. `Kaleido.Hosting.Http` exposes `AddHttpHosting(KaleidoHttpHostingOptions?)`, which groups code-supplied owner options and calls the lower neutral registration, shared HTTP mechanics, the local versioned Registry read, and the installed Process/Queryable HTTP adapters in one call. Its `MapKaleido()` maps this composed service's local catalog and installed capability routes. Hosts using owner registrations directly retain the explicit `MapProcess()`/`MapQueryable()` root behavior. A distinct `AddCentralRegistryHttpHosting(...)` registers Server, HTTP, Registry authority and its listener; the host still chooses a Registry store and explicitly maps `MapCentralRegistry()`. Neither method selects a store or implicitly joins a service to the central Registry. The central Registry authority never auto-starts on a capability host.

No empty `Kaleido.Queryable.Server`, gRPC package or alias for the retired `AddHosting()` is created merely to fill a proposed inventory. Normal ASP.NET host middleware and authentication remain the host's responsibility; registration and endpoint mapping are separate ASP.NET lifecycle phases.

## Consequences

The `AddHosting()` to `AddCapabilities()` rename is a pre-1.0 source break; update public API baselines, guide examples and README references together. New composed packages have focused ownership and acyclic dependencies, and the shipped package manifest and consumer gate include them. Route and authorization behavior stays in the owning adapters; composition selects those adapters but does not reimplement their runtime decisions. Local catalog behavior follows ADR 0053; no-central client calls require a target version.

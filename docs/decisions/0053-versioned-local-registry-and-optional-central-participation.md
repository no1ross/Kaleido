# 0053. Each service exposes its own versioned registry; central participation is optional

- **Status:** Accepted
- **Date:** 2026-11-26
- **Related:** #585, #632, #633, #553, #577; supersedes the per-service-registry removal and mandatory central participation in ADR 0040, and the no-local-registry mapping decision in ADR 0050

## Context

The central Registry is useful for cross-service discovery, current-version selection, availability and a shared view of all published services. Requiring every HTTP service and outbound client to participate prevents a service from describing or calling a known version when there is no central authority. The service already has a local Process/Queryable capability catalog and can project the HTTP bindings that its own endpoints serve. Publishing that catalog does not require a store, a lease or another host.

## Decision

Each HTTP capability service exposes a read-only `GET /{service}/{version}/registry` for the **one service version it serves**, whether or not central participation is enabled. It publishes only locally registered capabilities and their installed transport bindings, never registrations from other services. The host applies its effective ASP.NET authorization policies to caller-facing discovery; a service-credential read for outbound routing obtains the unfiltered service catalog, not a cached user-filtered view. The endpoint is independent of central-registry health, but its own host still has to be running. A standalone central Registry continues to own its distinct `/registry` authority API and store; local registry reads do not provide its instance writes, leases, heartbeats, aggregation or availability of other services.

`AddRegistryHttpParticipation()` remains an explicit opt-in. A participating service registers its own catalog and hydrates the central full registry for its outbound clients; a central outage keeps the existing last-good, partial behavior, not a switch to local discovery. Without central participation, a client must be given the **target service name and version**. It fetches only `/{target}/{version}/registry` through the configured gateway, validates the service/version and every published relative binding before calling the target, and revalidates a per-target cached document within bounded time. It must not guess a current version, crawl other services, construct execution paths in place of published bindings, trust arbitrary origins, or fall back silently between discovery modes. An unversioned outbound call in local mode fails explicitly. A hand-off continues on its pinned target version.

Composed HTTP service hosting registers shared HTTP and applicable capability adapters and makes the local read endpoint available with its service endpoints. Endpoint registration and mapping remain separate ASP.NET lifecycle phases: after `AddHttpHosting()`, the host selects the routes it maps with `MapKaleido()` and capability selections. A central authority host uses a separate explicit hosting entry point and store choice. `Kaleido.Queryable.Server` is not created without neutral behavior to own.

## Alternatives considered

- An unversioned `/{service}/registry` alias for the current version. Rejected: no central version chooser exists in local mode and a hand-off may be pinned to a different version.
- Treat a central outage as an instruction to contact each service's local registry. Rejected: changes discovery and trust semantics during a failure and produces inconsistent partial views.
- Register the central authority automatically from every service host. Rejected: a local catalog does not make that host a control Registry, and embedded authority/client cycles blur roles.
- Require a per-service address map or perform fan-out. Rejected: callers already know a target name/version and the gateway owns destinations.

## Consequences

This is a pre-1.0 routing and hosting contract change. Both modes use the same capability metadata, but a local catalog cannot claim central completeness or choose a current version. Caller-specific views require per-caller validators and must not become the service-credential cache. Existing central-mode clients and authority endpoints retain their behavior; no-central outbound calls require explicit versions. Documentation and functional tests must show both modes and the absence of hidden participation or fallback.

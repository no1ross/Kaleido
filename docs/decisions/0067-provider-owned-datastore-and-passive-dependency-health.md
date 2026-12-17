# 0067. Provider-owned datastore checks and passive dependency health

- **Status:** Accepted
- **Date:** 2026-12-17
- **Related:** #571, #669, ADR 0036, ADR 0064, ADR 0065, ADR 0066

## Context

Health probes run frequently and must not load the central Registry's entire store, count an unbounded outbox, or call every downstream service. A direct client already verifies only its configured target catalogs at startup and the HTTP pipeline already observes real calls and circuit state. A central participant already holds authority-provided availability. The authority records instance heartbeats and version availability. SQLite and MongoDB each have three service-store implementations sharing one service database and a separate control Registry database, while Redis is an optional derived cache.

## Decision

**One provider health check per underlying datastore, not per store interface.** Each explicit provider registration installs a cheap, read-only check for the database or cache it selects. SQLite and MongoDB each install one service-database check shared by context, outbox and idempotency stores, and a second check for a separately selected Registry database. Redis installs one optional cache check. Each selected, independently held in-memory store reports its in-process state without claiming durable connectivity. A custom provider owns its datastore check. Required stores affect readiness; optional Redis does not. Repeated registrations of the same database do not duplicate the check. The Registry authority does not perform a generic full-store read in its health callback.

**Participant health uses observations already made outside health checks.** Direct targets start verified by their explicit startup local-Registry reads; actual HTTP outcomes and the existing per-authority circuit breaker update held status, without a health-triggered call. Green means last verified or observed, not a guarantee of present reachability. In central mode the participant mirrors the aggregate availability and refresh state already received from the authority, whose `HeartbeatInterval` is carried in the availability document; there is no participant refresh option or fixed list of its own client versions. A failed downstream dependency is an Unhealthy non-readiness signal. The separate `kaleido-registration` check continues to describe first registration and first central read as readiness, so an unrelated downstream outage does not evict a working service.

**The control Registry reports its own data.** The authority calculates aggregate health from configured expected service versions, registered service/build instances and their heartbeat-derived Available, Degraded, Unknown or Unavailable state. A combined router's approved logical service/version targets contribute expectations; an approved-but-unregistered version or invalid approval reload reports Unhealthy without putting a physical VIP into Registry V1 or a health result. The authority never contacts registered instances for health. A background refresh on the authority's own heartbeat cadence publishes a sanitized summary, and the health callback reads only that summary; the authenticated status endpoint retains full detail. A wholly unavailable or missing expected service is Unhealthy, a partially ready or Unknown one Degraded. These dependency/completeness checks have no `ready` tag; hosts filter the `ready` tag for readiness rather than assuming the unfiltered all-check endpoint means readiness.

**Outbox health is a bounded threshold check.** The store returns at most `BacklogMaxCount + 1` due entries' count. At or below the limit the count is exact; above it the count signals threshold breach, not the exact backlog size, and the oldest-due lookup can be omitted. The existing relay-recency, due-age and host-selected failure status keep their meaning. All checks have bounded registration timeouts and generic descriptions without credentials, physical endpoints or raw store exceptions; providers log status transitions without per-probe noise.

## Alternatives considered

- One check per store implementation on a shared SQLite/MongoDB database duplicates connectivity work and treats one database as three independent failures. A single framework-wide generic store check cannot know the provider's cheap schema/connection probe.
- Calling configured direct targets or registered authority instances on every health request fans out and can hang; cached startup and heartbeat state plus real observed calls already provide bounded signals.
- Making every downstream outage a participant readiness failure removes otherwise useful services from traffic. A non-ready dependency check preserves the distinction while still reporting Unhealthy to operators.
- Exact due-event counts require scanning an arbitrarily large backlog just to answer whether a threshold was crossed.

## Consequences

Provider registrations and health results become explicit per datastore. The public outbox status/count contract changes before 1.0; provider implementations and host-owned custom stores must update together. No new Registry V1 origin, client refresh key, implicit store choice, default health HTTP route or provider-specific configuration section is introduced. The [deployment guide](../guide/deployment.md#health) describes tags, status meanings, costs and mapping.

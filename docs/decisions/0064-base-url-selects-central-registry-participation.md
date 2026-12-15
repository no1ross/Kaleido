# 0064. BaseUrl selects central Registry participation

- **Status:** Accepted
- **Date:** 2026-12-15
- **Related:** #575, #553

## Context

Direct HTTP targets and optional central discovery are both available, but a service with a configured central gateway still needs a separate method call to publish itself or hydrate outbound clients. A publisher that does not make outbound calls cannot use the client bundle to join the central authority. This makes configuration appear to select central mode while silently leaving the service local-only. The method-only central opt-in in [0062](0062-http-only-registry-and-aspnet-composition.md) is superseded by this decision; its direct-target and HTTP-only boundaries remain.

## Decision

A validated `Kaleido:BaseUrl` selects central Registry hydration when `AddClients()` is installed and central publication when an `AddHosting()` service has callable Process/Queryable HTTP bindings, even without outbound clients. Reader-only hosts hydrate but do not register an empty service. An explicit `AddRegistryHttpParticipation()` remains supported for individually registered hosts and is idempotent with composed registration. `Kaleido:Targets` continues to select pinned, app-only verified local catalogs and cannot be combined with BaseUrl; central calls do not fall back to direct targets on failure. A central authority cannot also participate as a Registry client, regardless of registration order. Store selection, listener setup, credentials and ASP.NET authentication remain host responsibilities.

## Alternatives considered

Retaining a required participation method beside BaseUrl leaves a configured publisher silently unregistered, particularly without outbound clients. Registering the client and authority automatically in `AddKaleido()` would make neutral hosts unexpectedly start network work and would obscure host roles. Allowing authority and participant registrations to replace one another's Registry source would make behavior depend on call order.

## Consequences

Existing hosts that configure BaseUrl and call `AddClients()` or publish capabilities through `AddHosting()` now participate without an extra call and need gateway connectivity and appropriate service credentials at startup. Hosts that only configure direct Targets remain local-only. Deployment documentation and tests must distinguish reader-only hydration, callable publishers and dedicated authorities; Registry V1 remains origin-free.

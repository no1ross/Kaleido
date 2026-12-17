# 0065. Optional combined central Registry and YARP router

- **Status:** Accepted
- **Date:** 2026-12-16
- **Related:** #670, #553, #575

## Context

The existing direct-target mode needs no central authority. Central mode selected by `Kaleido:BaseUrl` can use an independently managed external router, but a deployment may instead want a framework-provided combined authority/router host. Registry V1 publishes service-relative callable HTTP operations, not physical origins; allowing participants to supply their own VIP would turn discovery into an unapproved forwarding authority. The existing neutral Registry.Server must not acquire ASP.NET/YARP or become mandatory for direct hosts.

## Decision

Ship a separate, optional `Kaleido.Registry.Router` package with a vetted YARP dependency. `AddCentralRegistryRouter()` explicitly composes a central authority with a router; `MapKaleidoRegistryRouter()` maps the authority's own `/registry` API and only approved capability proxy routes. A dedicated authority without YARP still uses `AddCentralRegistry()`. A combined host chooses its own store, listener, authentication and deployment-approved `(service name, exact version, origin)` map under `Kaleido:Registry:Router`; none of these is inferred from V1 data or provided by registrants. Calls select an exact version through existing target headers and are forwarded only at safe published `{operation, method, path}` bindings, without a separate route prefix. Missing, duplicate, unapproved or ambiguous selectors fail before forwarding. The destination independently authorizes the caller, and redirect-following cannot move credentials to another origin.

The router reads the existing unfiltered, store-backed authority view through an internal one-way seam. It publishes immutable YARP snapshots only when the effective approved service/version/method/path route set or VIP map changes; a heartbeat or an availability transition alone does not churn routes. Unavailable services retain their approved routes until their approval or published binding is removed. A live config reload removes approvals immediately; new/rotated VIPs require a successful fresh authority read. On a temporary store outage, only last-good routes still approved by configuration remain. Separate nodes poll through HybridCache: state convergence is bounded by its view TTL plus the router refresh cadence, while VIP config rollout belongs to the deployment. Redis does not broadcast YARP configuration or guarantee immediate cross-node invalidation.

## Alternatives considered

Adding YARP to Registry.Server or ordinary Registry.Hosting makes a router mandatory or couples neutral authority state to ASP.NET. Putting VIPs in Registry V1 trusts participant-controlled origins. Updating YARP routes on every heartbeat causes churn without changing callable bindings. Removing routes merely because a service reports Unavailable conflates readiness with destination approval. Fallback to an unverified origin on a cache/store failure risks wrong-version forwarding.

## Consequences

Combined mode is a separately installed package with a new host API and trusted configuration surface. The existing direct and central-with-external-router modes, Registry V1 DTOs, target headers and destination authorization remain intact. Hosts must distribute approved VIP changes to every node, configure real authentication and TLS, and monitor the bounded polling delay. Unit, TestServer, package-consumer and multi-node tests exercise fail-closed selection and live route changes.

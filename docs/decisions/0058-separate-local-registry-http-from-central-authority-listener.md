# 0058. Separate local Registry HTTP from the central authority listener

- **Status:** Accepted
- **Date:** 2026-12-03
- **Related:** #647, #642; refines the package ownership in [0053](0053-versioned-local-registry-and-optional-central-participation.md) and [0054](0054-composed-client-and-http-host-entry-points.md)

## Context

The Registry V1 contract and the Process/Queryable runtime rules are now service-local. A service must be able to publish and test `GET /registry` without starting or building the central authority. The previous `Kaleido.Registry.Http.Server` contained both the local read and the authority's registration, availability and status endpoints, and directly referenced `Kaleido.Registry.Server`; its old preview DTO usage blocked peer-to-peer hosts. The central authority implementation and its tests need to remain in this repository for now, with a potential separate repository later. Services still need one SDK client supporting both direct peers and an explicitly configured central Registry.

## Decision

1. Keep `Kaleido.Registry.Http.Server` as the service-local V1 HTTP listener. It composes the same startup-cached `ServiceDefinition` as Process and Queryable execution, serves a `RegistryDocument` at the service origin, and has no dependency on `Kaleido.Registry.Server` or a client.
2. Preserve central-only HTTP endpoints, publication validation, filtered aggregate and their fixtures in `Kaleido.Registry.Control.Http.Server`, which may reference the authority. Local hosting maps only local capability and Registry routes; authority hosting hooks live with the central listener. Do not turn the old preview DTOs into compatibility models to make the central project build.
3. Keep the Registry SDK client unified: a service uses the same client and resilient transport pipeline for a pinned peer-local read or explicit central participation. This decision separates **server implementation** ownership, not client capability or the V1 data contract.
4. Track the central authority's V1 migration and eventual repository extraction separately. During the bottom-up migration, passing local-owner gates do not assert that the retained authority implementation or the full solution builds.

## Alternatives considered

- **Port the entire control authority merely to expose local `/registry`.** Rejected: the store, lease and rolling-build decisions do not belong in the peer listener's gate.
- **Delete the control source and tests.** Rejected: they remain relevant for the separate authority migration and should be preserved.
- **Split the SDK client into a peer-only client and a control-only client.** Rejected: service developers need one client supporting both destinations and the same resilience.

## Consequences

Peer-to-peer hosts can publish and test V1 capability meanings without installing a central Registry client or provider. Central-only source and tests remain tracked but need their own V1 owner gate; an intermediate local commit must record that known broken dependent rather than claim a full-solution pass. Destination authorization is still enforced by each capability endpoint, not granted by the Registry document.

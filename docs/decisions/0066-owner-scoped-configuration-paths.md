# 0066. Owner-scoped configuration paths for Kaleido hosts

- **Status:** Accepted
- **Date:** 2026-12-17
- **Related:** #569, ADR 0030, ADR 0064, ADR 0065

## Context

Kaleido's configuration needs explicit boundaries between shared service identity, server authorization, outbound transport clients and the optional central Registry authority. These concerns have distinct package owners, validation and host roles. A direct service, central participant, dedicated authority, combined router and MCP reader must not accidentally share a configuration section or infer a physical destination from Registry V1. This decision defines the canonical owner-scoped layout for the unreleased configuration surface.

## Decision

`Kaleido` binds foundation `ServiceName`, `ServiceVersion`, `DisplayName` and `Description`. `Kaleido:Server` binds `AuthorizationMode` and `DefaultAuthorization:*`; `Kaleido:Client` binds `BaseUrl`, `Targets:[]`, `OnBehalfOfCalls` and `Resilience:*`. `Kaleido:Registry:Authority` binds central authority settings and its nested `Cache:*`. The local reader uses `Kaleido:Registry:LocalReaderPolicy`, and the combined router uses `Kaleido:Registry:Router:*`. Process, Queryable, Events, Mcp and OpenTelemetry each use their owner-scoped sections. The public `KaleidoOpenTelemetryOptions.SectionName` is the full `Kaleido:OpenTelemetry` path, while standard `OTEL_*` overrides retain precedence. The complete leaf inventory is [the configuration reference](../CONFIGURATION.md).

`Kaleido:Client:BaseUrl` selects optional central hydration for `AddClients()` and publication by `AddHosting()` with callable capabilities, including hosts without `AddClients()`. Direct `Targets` are mutually exclusive with central BaseUrl and verified at startup. The dedicated authority and combined router require explicit host roles and stores; the router's trusted VIP approvals are validated and live-reloadable, unlike usual options snapshots. The local reader is separate from the authority's full-reader policy. `Kaleido:Http` has no bindable JSON leaf; store/provider selection, authentication and credentials are host-owned.

**ADR 0030 precedence applies:** defaults < code-supplied immutable options < per-setting configuration overlay, on a copy, validated at owner registration. Process/Queryable defaults may inherit the Server rule in Hosting; neither duplicates that rule. Eventing and Client resilience share a value shape, not a configuration instance or default schedule. Standard `OTEL_*` overrides retain their protocol validation.

## Alternatives considered

A flat `Kaleido` root or standalone resilience and cache sections would obscure ownership and risk configuring a section that its intended owner does not bind. Making every setting live-reloadable conflicts with startup snapshots and owner validation; the router's destination approvals are a specific exception. Putting physical origins in Registry V1 or combining direct and central targets would violate the destination trust boundary.

## Consequences

Each host selects only the sections for its installed owners and keeps credentials in external secret sources. The JSON host profiles illustrate these roles, and the configuration reference records every bindable leaf. Existing ADR 0030 precedence and the central-participation/router host semantics remain authoritative. A configuration drift gate should protect the initial layout as new owners are added.

# 0061. Direct clients pin one configured transport per service version

- **Status:** Accepted
- **Date:** 2026-12-10
- **Related:** #658; supersedes ADR 0060's one-transport-per-caller-host registration decision and ADR 0056's background direct-target prefetch/conditional per-call refresh; retains their prohibition on cross-protocol retry and ADR 0059's wire/TLS decisions

## Context

A caller host may use HTTP-only, gRPC-only and dual-protocol services at the same time. ADR 0060 made `AddHttpClients()` and `AddGrpcClients()` mutually exclusive, so a library naming only the neutral Process/Queryable factories could not call all of them. A service host may publish HTTP, gRPC or both at the service-version level; Queryable and Process do not make separate transport choices. Registry V1 already distinguishes service identity (`ServiceReference`), advertised service-level `routing[].transports[]`, and the operation-specific HTTP paths or gRPC methods in capability bindings. None supplies a physical origin. A direct client must know which protocol to use for its first local Registry read before it can inspect that document.

## Decision

1. **The host installs adapters; libraries remain neutral.** A reusable library references only `Kaleido.Clients` for its Process/Queryable/Registry client contracts. An executable host calls `AddHttpClients()` and/or `AddGrpcClients()` in either order. Both registrations are permitted for direct targets: their own Registry readers and capability factories remain keyed by transport, while the host-only `Kaleido.Clients.Hosting` composition registers one unkeyed neutral Process and Queryable factory. The contracts bundle contains no runtime dispatch. Central participation still chooses one explicit transport, independently of this direct mode.
2. **Configuration fixes the transport for a target.** Each mixed direct `Kaleido:Targets` entry identifies one approved `(ServiceName, ServiceVersion, BaseUrl origin, Transport: http|grpc)`. `Transport` governs the app-only Registry read and every subsequent Process and Queryable call to that exact service version; it is not a fallback preference. A host with only one installed adapter may omit it and use that adapter. The target's published service-level route must confirm the configured protocol; each requested operation must still have a valid binding for that same protocol. An absent operation is unsupported, not a reason to try another protocol. A service hosting both can be configured as either HTTP or gRPC by different callers without publishing a different identity.
3. **Hydrate before serving and hold the catalog.** During startup, the host reads and validates every configured direct target's local Registry using the chosen app-only protocol and origin. An unavailable, unauthorized or invalid catalog prevents startup rather than permitting an unverified route. The checked document is held in memory for this host's lifetime. Calls resolve service/version and published bindings from that snapshot; they do not perform a Registry network read or change transport. Restart the caller host to adopt a target's new publication. A service-only factory request needs exactly one configured version; hand-offs stay pinned to the selected target version.
4. **No cross-protocol retry or credential substitution.** A network failure, a missing binding or a possibly-sent keyed Process write never causes another protocol to run. The gRPC and HTTP replay formats differ. Registry hydration uses app-only credentials; a capability invocation uses the actual caller credential or an explicitly service-owned call, never the discovery credential as a substitute.

## Alternatives considered

- Probe the other protocol after a failed local Registry read or capability call: rejected because failure cannot establish protocol support or prove a write was unsent.
- Choose a different transport for each Process step, state read or Queryable operation: rejected for direct clients; transport is fixed for the configured service target, while bindings only describe how its selected protocol invokes an operation.
- Place runtime dispatch in the `Kaleido.Clients` contracts bundle or make the gRPC setup package depend on HTTP: rejected because libraries must not acquire host setup and gRPC-only hosts must not acquire HTTP implementations.

## Consequences

Mixed direct hosts configure a transport per target and have an explicit startup dependency on every configured target's Registry. No new Registry V1 schema or capability/route ownership is introduced. An existing direct-only host must decide whether to configure every target and accept this startup dependency; central Registry participation retains its separately managed hydration and availability semantics. The caller's one neutral factory selects the configured protocol implementation for a pinned target; it is not a third wire client.

# 0059. gRPC wire and dual-transport hosting

- **Status:** Proposed
- **Date:** 2026-12-05
- **Related:** #560, #557, #647; complements [0044](0044-process-server-idempotency-ownership.md), [0056](0056-service-local-registry-and-direct-targets.md) and [0057](0057-versioned-registry-contract-and-public-package-boundary.md)

## Context

Kaleido's neutral Process, Queryable and Registry contracts are used by HTTP today. A second transport must serve those same capabilities and the Registry's local and central lifecycle without copying business rules into another runtime. Registry V1 describes logical operations but never a physical destination; its `Kaleido.Contracts` package has no consumer dependencies. The HTTP adapter stores idempotency replays in an HTTP-specific format. gRPC requires HTTP/2, while the host may also serve HTTP/1.1.

## Decision

1. gRPC adapters own their protobuf envelope contracts, service definitions, generated `.proto` and mapping to neutral C# contracts. `Kaleido.Contracts` keeps its zero-consumer-dependency boundary and is not annotated with protobuf attributes. Fixed Process, Queryable and Registry fields use protobuf messages. Application-defined step inputs/results and query records discovered at runtime travel as bounded JSON bytes inside those envelopes; the effective V1 definitions, not the JSON encoding, determine their declared meaning. Prove round trips and proto compatibility in a spike before extending the transport.
2. Installed gRPC adapters contribute service/method bindings and logical routes to the same V1 service definition as HTTP. Neither transport publishes an origin or guesses one from an instance id. The authority validates every published transport with an installed validator; a missing validator cannot turn an unverified binding into an active route. Direct clients use configured trusted service/version origins; optional central clients use a configured gateway. The client's selected version remains pinned throughout a call and hand-off.
3. Each capability has one neutral runtime and store regardless of which installed protocol invokes it. A host may map HTTP and gRPC together without installing either transport implicitly. Authentication and authorization run at the host boundary for both; gRPC adapters carry validated caller identity, request/process correlation and per-hop actor metadata without treating caller-supplied routing metadata as authorization. Error codes, rejection, conditional reads and idempotency admission retain their neutral meanings, with protocol-specific status and replay encoding.
4. When both outbound adapters are installed and advertised, a composed client prefers gRPC. Falling back to HTTP is allowed for reads and for calls known not to have been sent. A Process write that may have reached its target does not switch protocols, even with an idempotency key: HTTP's stored replay bytes are not a gRPC answer. The client reports an unknown outcome so a caller can inspect state before retrying. A later cross-protocol replay guarantee would require a separately proven neutral representation.
5. The deployment owns TLS and listener layout. On distinct ports a service can serve ordinary HTTP and cleartext HTTP/2 (h2c) gRPC inside a trusted network; one shared port for HTTP/1.1 and gRPC requires TLS and HTTP/2 ALPN negotiation. Test both layouts with real Kestrel, using disposable test certificates. Kaleido does not provision production certificates or decide where a gateway terminates TLS.

## Alternatives considered

- Annotate the public V1 records for code-first protobuf: rejected because it adds a protobuf consumer dependency to `Kaleido.Contracts` and couples language-neutral definitions to one transport.
- Derive the existing HTTP JSON from `.proto`: rejected because proto JSON mapping changes the published HTTP wire's default and number semantics.
- Put the entire request and response into one opaque JSON blob over gRPC: rejected because it provides no stable protobuf envelope or independently checkable method contract.
- Retry a possibly sent keyed write over another transport: rejected because an admitted replay is currently protocol-specific and an uncertain outcome must not silently run again.
- Share an h2c listener between HTTP/1.1 and gRPC without TLS: rejected because cleartext HTTP/2 needs prior knowledge and cannot be negotiated as the shared port requires.

## Consequences

Transport-specific DTOs and converters add code, but the neutral runtime and zero-dependency Registry V1 boundary remain intact. The spike must prove stable field numbers, round-trip fidelity for nested/nullable values and independent `.proto` consumption; if it fails, revise this proposed ADR before extending the adapters. Support for standalone gRPC and a host with both protocols must be verified with the same Process state, authorization and published capabilities. TypeScript HTTP clients may remain HTTP-only and are not a prerequisite for this decision.

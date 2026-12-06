# 0060. Explicit client transport registration without protocol fallback

- **Status:** Proposed
- **Date:** 2026-12-05
- **Related:** #560; supersedes only the outbound transport-choice and fallback decision in [0059](0059-grpc-wire-and-dual-transport-hosting.md), retains its protobuf, neutral-runtime and TLS decisions; follows [0056](0056-service-local-registry-and-direct-targets.md)

## Context

The initial gRPC design in ADR 0059 proposed a composed client that preferred gRPC and sometimes retried over the separate HTTP/JSON API. Kaleido's gRPC protobuf RPCs and HTTP JSON operations are different methods and wire shapes. A generic HTTP/2 negotiation failure or gRPC exception does not translate one into the other, and a possibly sent write cannot reuse another transport's idempotency replay. Explicit direct targets already identify a trusted service/version origin; the service's V1 publication lists its installed logical operation bindings but contains no deployed VIP.

## Decision

1. **Client registration chooses one protocol.** A gRPC Registry, Process or Queryable client sends gRPC only, and an HTTP client sends HTTP only. Configuration of an approved direct target contains service name, exact version and origin, not the server's protocol list. When an application needs both clients, it chooses them explicitly by named/keyed registration or rejects an ambiguous unkeyed registration. No neutral client silently prefers a transport.
2. **Publication confirms callability, not destination.** A client checks that the service/version's V1 catalog publishes its selected transport and the exact operation binding. A gRPC client requires its gRPC Registry endpoint and matching capability RPC; it does not try HTTP Registry discovery, switch to an HTTP binding on `UNIMPLEMENTED` or retry after a connection failure. The reciprocal restriction applies to HTTP clients. A missing/mismatched binding fails before sending a capability request.
3. **No cross-protocol retry.** Reads as well as writes stay on the registered client transport. Errors are surfaced through that transport's error contract. A Process write whose result is uncertain must report an unknown outcome rather than issue an HTTP write. A protocol's own separately justified idempotent retries may still use its own replay representation; the neutral Process admission store remains shared.
4. **One TLS listener by default.** A host may explicitly map HTTP and gRPC adapters on one HTTPS listener using ALPN for HTTP/1.1 and HTTP/2. Distinct ports remain a deployment option. Sharing a port, a configured Registry/router origin or a VIP does not translate protobuf to JSON and does not change client registration. An optional router's service/version-to-VIP map is supplied by deployment configuration, never by a service instance.

## Alternatives considered

- Automatically prefer gRPC and fall back to HTTP for a read or a proven-unsent request: rejected for this API because the owner chooses protocol at registration, not by probing or failure classification.
- Ask every client target to declare whether its server is configured for HTTP or gRPC: rejected because installed adapters and published bindings supply that information; direct-target configuration supplies only the trusted origin.
- Place Process, Queryable or Registry protobuf services in generic gRPC infrastructure: rejected because capability wire and mapping belong to their capability-specific adapters; only truly common transport mechanics belong in generic packages.

## Consequences

The Registry target selector accepts exactly one requested transport and does not expose an automatic fallback API. Existing HTTP client registration and public direct-target options remain usable while lower shared target validation is introduced. gRPC client packages must implement actual Registry and capability lifecycles independently of `Kaleido.Http.*`; composed tests may host both transports but gRPC-only tests must not depend on HTTP adapters. The TypeScript HTTP client and managed YARP router remain separate work. This record does not assert that incomplete, non-packable gRPC adapters are ready to ship: complete the end-to-end #560 gates before doing so.

# Architecture decision records

Framework-shaping decisions, with the alternatives considered and why. Issues and PRs track
*work*; these records keep the *reasoning*, which often spans several issues.

## Process

- One decision per file: `NNNN-short-title.md`, numbered in the order written.
- Status is **Proposed**, **Accepted** or **Superseded by NNNN**.
- Records are never rewritten. To change a decision, write a new record and mark the old one
  superseded.
- Each record links the issues and PRs it relates to.
- Any change that shapes the framework (its contracts, boundaries or principles) gets a record.

## Index

| # | Decision | Status | Related |
| --- | --- | --- | --- |
| [0001](./0001-process-engine-not-decision-maker.md) | Kaleido is a process engine, never a business decision maker | Accepted | foundational |
| [0002](./0002-information-request-contract.md) | Information requests use Kaleido's own contract, modelled on the FHIR Questionnaire structure | Accepted | #142 |
| [0003](./0003-schema-not-content.md) | The framework owns the schema, the implementer owns the content; two kinds of steps | Accepted | #142 |
| [0004](./0004-requests-travel-with-the-required-step.md) | Information requests travel only with the required step; `AwaitingInformation`; `RequiredStep` as an object | Accepted | #142 |
| [0005](./0005-execution-state-only.md) | Kaleido stores only the pending request; history is the implementer's | Accepted | #142 |
| [0006](./0006-structural-validation-and-next-step-gate.md) | Structural-only answer validation; only next steps run | Accepted | #142 |
| [0007](./0007-input-metadata-for-ai.md) | Input metadata is a published hint, nudged by analyzer warnings; verbatim text; AI safeguards live in the adapter | Accepted | #142, #140 |
| [0008](./0008-rejected-outcome-and-retryable-exceptions.md) | Correctable input is rejected without changing the process; unexpected errors are retryable | Accepted | #237, #238 |
| [0009](./0009-unknown-process-id-only-on-handoff.md) | An unknown process id starts a process only on a handoff | Accepted | #140 |
| [0010](./0010-no-case-level-guardrails.md) | Kaleido has no case-level guardrails: no process ownership, no transfer | Accepted | #194 |
| [0011](./0011-mcp-lists-every-tool-the-caller-may-use.md) | The MCP adapter lists every tool the caller may use; the process stays the gate | Superseded by 0016 | #230 |
| [0012](./0012-events-at-least-once-through-the-store.md) | Events reach the publisher at least once, through an outbox in the store | Accepted | #240 |
| [0013](./0013-event-payloads-classified-and-redacted.md) | Event payloads stay complete; classified values are redacted before the outbox | Accepted; its redaction policy amended by [0025](./0025-event-redaction-policy.md) | #139 |
| [0014](./0014-kaleido-telemetry-only-what-kaleido-observes.md) | Kaleido emits telemetry only for what Kaleido alone can observe; OTel parts are switchable | Accepted | #109 |
| [0015](./0015-declared-step-behavior.md) | Step behavior (destructive, external, confirmation) is declared; idempotence derived; classifications published | Accepted | #137 |
| [0016](./0016-mcp-front-door-tool-listing.md) | The MCP adapter can list a front door (derived from initial steps and their lookups); open steps arrive in `next` and run with `call_tool` | Accepted | #338 |
| [0017](./0017-transport-contract-placement.md) | Historical HTTP contract placement and shared snapshot-store seam; shared core shapes remain supported wire contracts | Superseded by [0039](./0039-protocol-neutral-package-boundaries.md) | #298, #293, #448, #581 |
| [0018](./0018-options-are-startup-inputs.md) | Options are startup inputs: no defensive copies; KAL0015 stays the immutability rule, no deep-immutability analyzer | Superseded in part by 0030 | #294, #305 |
| [0019](./0019-idempotent-execution-admission.md) | Idempotent execution: an `Idempotency-Key` is admitted before its step runs; at most once per key, not exactly-once external work | Accepted | #285 |
| [0020](./0020-three-store-contracts.md) | Three store contracts, one concern each: process state, event outbox, idempotent requests; the context and outbox stores share a database | Accepted; its store coupling amended by [0023](./0023-outbox-integration.md) | #285 |
| [0021](./0021-authenticated-by-default.md) | Authorization is enforced by default (`Authenticated`); an open host sets `None` explicitly | Accepted | #288 |
| [0022](./0022-call-credentials.md) | One credential model for every outgoing call: a host-owned provider per destination and purpose; a caller's call never uses the host's own credentials. Provenance behind a front door: informational origin end to end, trusted actor per hop | Superseded by [0038](./0038-the-authentication-model.md) (the provider seam; provenance stays) | #287, #402 |
| [0023](./0023-outbox-integration.md) | Outbox integration: Kaleido owns *when* an event belongs to a state transition, the outbox integration owns *how* it is stored and delivered; built-in outbox (default), the host's own, or direct publication; transactions from persistence packages | Accepted | #408 |
| [0024](./0024-conditional-questions.md) | Conditional questions (`enableWhen`): Kaleido decides which questions apply - in validation, the MCP adapter's rounds and UIs - never the agent | Accepted | #235 |
| [0025](./0025-event-redaction-policy.md) | Events have their own redaction policy (`AddEventRedaction`), separate from the host's log redaction (`AddRedaction`) | Accepted; erratum on the method's name (#457) | #278, #457 |
| [0026](./0026-versioning-concept.md) | Historical capability-version model and in-flight process rules; later decisions remove capability versions and pin processes to versioned service routes | Superseded in part by [0029](./0029-capabilities-have-no-version.md) and [0040](./0040-central-registry-only-and-versioned-routes.md) | #197, #474, #581 |
| [0027](./0027-forward-caller-token-kept-with-guards.md) | `ForwardCallerToken()` stays as a stated single-audience choice (OAuth-protected MCP uses a per-service exchange); credentials sent over plain HTTP are reported at startup; a client's route prefix must be a service name | Superseded by [0038](./0038-the-authentication-model.md) | #434 |
| [0028](./0028-stores-are-chosen-explicitly.md) | Historical explicit-store choice with implicit defaults and `AddInMemoryStores()` | Superseded by [0048](./0048-explicit-provider-registration-without-default-stores.md) | #438, #598 |
| [0029](./0029-capabilities-have-no-version.md) | Capabilities have no version: the name is the identity; `Version` is removed from the attributes, registry, wire, state, events and telemetry; ADR 0026's other rules stand | Accepted | #474 |
| [0030](./0030-options-are-immutable-configuration-overrides-code.md) | Options are immutable records with no builders; registration takes an optional options object; configuration overrides code setting by setting; Kaleido never changes a supplied value (invalid values stop startup) | Accepted | #445 |
| [0031](./0031-information-requests-have-an-exchange-identity.md) | An information request has an exchange identity issued by Kaleido for each time the questions are put (kept across conditional rounds); answers echo it and answers to an earlier exchange are rejected (`pro_information_response_stale`) before any handler runs | Accepted | #442 |
| [0032](./0032-public-api-at-1-0.md) | The public API at 1.0, reviewed type by type: every public type kept in a role (contract, seam, DTO/options, constant); `missing_step_result` and `missing_base_url` take their area prefixes | Accepted | #447 |
| [0033](./0033-process-lifecycle-and-admission.md) | A process ends as complete (nothing available, or a handler's `Complete()`), a business failure (a hard stop) or a hand-off (the target owns it; a hand-back reopens it); an ended process admits no step (`pro_process_ended`), and only a handler result changes the state | Accepted | #512, #534 |
| [0034](./0034-unsaved-step-outcomes.md) | A step whose outcome cannot be saved: answered as having run (`pro_outcome_pending_recovery` / `pro_outcome_not_saved`), kept in memory and saved by a recovery service when the store is back, the process refused meanwhile (`pro_process_recovering`); retries belong to the store provider | Accepted | #537 |
| [0035](./0035-runtime-support-window-at-1-0.md) | Historical `net8.0` target and support-window choice; dependency guidance was revised in [0052](./0052-net8-compatible-package-lines.md) | Target superseded by [0055](./0055-net10-only-runtime-target.md) | #528, #579 |
| [0036](./0036-stores-scoped-by-service-and-a-shared-outbox-relay.md) | Every store record is scoped by the service and its version, passed explicitly (`ProcessKey`), so services and versions may share a database; every service writes its events, and one relay (`AddOutboxRelay<TPublisher>()`, on any host) publishes them; the host's own outbox and direct publication are removed | Accepted; optional-version assumption superseded by [0043](./0043-required-service-identity-and-shared-authorization-declarations.md) | #552 |
| [0037](./0037-the-control-registry.md) | Initial control-registry design: push registration, caller-filtered discovery, store-owned state and versioned gateway routes; implementation phases completed in ADR 0040 | Superseded by [0040](./0040-central-registry-only-and-versioned-routes.md) | #553, #581 |
| [0038](./0038-the-authentication-model.md) | The host authenticates (plain ASP.NET, claims mapped by the host), ASP.NET authorizes every surface; a call made for a caller forwards its token (`Forward`, the default) or carries the token the host's own handler exchanged (`Exchange`, required on an MCP host); the service's own calls carry its app-only token; the credential provider seam is removed | Accepted; transport, caller-chain and health details follow [0068](./0068-tls-caller-chain-and-always-on-health.md) | #574 |
| [0039](./0039-protocol-neutral-package-boundaries.md) | Historical Platform, Client and Server package boundaries | Superseded by [0041](./0041-capability-owned-project-boundaries.md) | #581, #577 |
| [0040](./0040-central-registry-only-and-versioned-routes.md) | One authoritative registry, versioned logical gateway routes, registry-driven clients and HybridCache; no service registries or host fan-out | Accepted in part; content-hash rule superseded by [0045](./0045-registry-publication-build-identity-and-snapshot-versions.md), combined-mapper clause by [0050](./0050-explicit-http-host-mapping.md), mandatory central and service-local URL clauses by [0053](./0053-versioned-local-registry-and-optional-central-participation.md) and [0056](./0056-service-local-registry-and-direct-targets.md) | #581, #577, #553, #610, #624 |
| [0041](./0041-capability-owned-project-boundaries.md) | Project and registration boundaries follow behavioral ownership; migrate from the foundation outward | Accepted | #585, #586, #588 |
| [0042](./0042-event-types-belong-to-capabilities.md) | Process and Queryable own their event discriminators, not lower-level Eventing | Accepted | #585, #589, #590 |
| [0043](./0043-required-service-identity-and-shared-authorization-declarations.md) | Every service has a version, InstanceId is internal, and shared authorization declarations/metadata live in Core | Accepted | #585, #586, #588, #595 |
| [0044](./0044-process-server-idempotency-ownership.md) | Generic Process owns state/transactions; Process.Server owns neutral idempotency admission and opaque replay | Accepted | #589, #587, #600, #602 |
| [0045](./0045-registry-publication-build-identity-and-snapshot-versions.md) | Registry contracts/server/client split, service Product BuildVersion publications, provider-owned storage and neutral snapshot versions | Accepted | #585, #610, #611, #577 |
| [0046](./0046-neutral-queryable-outbound-client-requests.md) | Queryable outbound client methods take neutral QueryRequest; HTTP adapters convert to wire requests and use published Registry bindings | Accepted | #585, #615, #616, #577, #530 |
| [0047](./0047-process-response-step-identity-registry-owned-bindings.md) | Process uses neutral results/state; Registry alone owns callable step bindings | Accepted | #585, #619, #617, #618, #577 |
| [0048](./0048-explicit-provider-registration-without-default-stores.md) | No implicit store implementations; Hosting checks store presence, not technology | Accepted; temporary package placement/ordering superseded by [0049](./0049-one-provider-per-store.md) | #585, #598, #597, #559, #587 |
| [0049](./0049-one-provider-per-store.md) | One explicit provider per store; concrete memory implementations and aggregate/per-store selection live in Provider.InMemory | Accepted | #585, #559, #598, #623 |
| [0050](./0050-explicit-http-host-mapping.md) | Hosting.Http explicitly maps chosen capability or central Registry endpoints; distributed discovery remains central and opt-in | Accepted | #585, #624, #611, #582 |
| [0051](./0051-mcp-uses-service-identity.md) | MCP initialize reports the host's one Kaleido ServiceName/ServiceVersion; Registry BuildVersion remains separate, and MCP options use shared startup binding | Accepted | #585, #625, #463 |
| [0052](./0052-net8-compatible-package-lines.md) | Historical net8-compatible dependency selection | Superseded by [0055](./0055-net10-only-runtime-target.md) | #630, #585, #579 |
| [0053](./0053-versioned-local-registry-and-optional-central-participation.md) | Each service version exposes its own caller-filtered registry; central participation is opt-in; local-mode callers know the target version | Accepted in part; local URL prefix, gateway-only local discovery and no-direct-origin clauses superseded by [0056](./0056-service-local-registry-and-direct-targets.md) | #632, #585 |
| [0054](./0054-composed-client-and-http-host-entry-points.md) | Historical composed client and HTTP hosting package layout | Superseded by [0062](./0062-http-only-registry-and-aspnet-composition.md); direct origin rules revised by [0056](./0056-service-local-registry-and-direct-targets.md) | #633, #585, #659 |
| [0055](./0055-net10-only-runtime-target.md) | Runtime packages require .NET 10; analyzers stay netstandard2.0 for compiler hosts | Accepted; supersedes 0035's target and 0052's net8-only package lines | #579 |
| [0056](./0056-service-local-registry-and-direct-targets.md) | Service-local `/registry` and unprefixed Process/Queryable endpoints; explicit direct targets, pinned lookups and transport-owned authority validation | Accepted in part; direct-client background prefetch and per-call refresh superseded by [0061](./0061-mixed-direct-client-transport-selection.md) | #641, #643, #644 |
| [0057](./0057-versioned-registry-contract-and-public-package-boundary.md) | Registry V1 data definitions, versioned schema and dependency-free package boundary | Transport route/binding shape superseded by [0062](./0062-http-only-registry-and-aspnet-composition.md); versioned data boundary retained | #647, #642, #659 |
| [0058](./0058-separate-local-registry-http-from-central-authority-listener.md) | Historical separate local and central Registry HTTP packages | Package layout superseded by [0062](./0062-http-only-registry-and-aspnet-composition.md); separate host roles retained | #647, #642, #659 |
| [0059](./0059-grpc-wire-and-dual-transport-hosting.md) | Historical gRPC wire and dual transport hosting | Superseded by [0062](./0062-http-only-registry-and-aspnet-composition.md) | #560, #557, #647, #659 |
| [0060](./0060-explicit-client-transport-registration.md) | Historical HTTP/gRPC client choice | Superseded by [0062](./0062-http-only-registry-and-aspnet-composition.md); no cross-protocol retry retained | #560, #659 |
| [0061](./0061-mixed-direct-client-transport-selection.md) | Historical per-target protocol choice with startup Registry hydration | Transport selection superseded by [0062](./0062-http-only-registry-and-aspnet-composition.md); pinned verified startup cache retained | #658, #659 |
| [0062](./0062-http-only-registry-and-aspnet-composition.md) | HTTP-only Registry V1 bindings and explicit ASP.NET/service versus authority host roles | Accepted in part; retained `.Http` package layout superseded by [0063](./0063-transport-contracts-and-client-host-infrastructure.md), method-only central participation by [0064](./0064-base-url-selects-central-registry-participation.md) | #659, #658, #560, #585, #661 |
| [0063](./0063-transport-contracts-and-client-host-infrastructure.md) | One shared data-only transport contract with separate outbound and ASP.NET infrastructure | Accepted | #661, #659, #585 |
| [0064](./0064-base-url-selects-central-registry-participation.md) | Configured BaseUrl selects central hydration for clients and publication for callable HTTP hosts; authorities remain separate | Accepted; supersedes 0062's method-only participation choice | #575, #553 |
| [0065](./0065-optional-combined-registry-router.md) | Optional combined Registry/YARP host with trusted reloadable destinations and bounded authority-driven routes | Accepted | #670, #553 |
| [0066](./0066-owner-scoped-configuration-paths.md) | Canonical owner-scoped server, outbound client and Registry authority/cache configuration; ADR 0030 precedence applies | Accepted | #569 |
| [0067](./0067-provider-owned-datastore-and-passive-dependency-health.md) | Provider checks per underlying datastore; passive participant and authority status with bounded outbox health | Accepted | #571, #669 |
| [0068](./0068-tls-caller-chain-and-always-on-health.md) | Require HTTPS by default, trust bounded caller-chain headers only from configured peers, and map liveness/readiness automatically | Accepted; supersedes 0027's warn-only HTTP choice and extends 0038 | #574 |
| [0069](./0069-opt-in-process-state-retention.md) | Opt-in bounded cleanup of terminal Process state per service/version; hand-offs are never purged | Accepted | #555, #552 |
| [0070](./0070-opt-in-input-item-types-in-registry.md) | Shared questionnaire-style input item types are optional Registry hints for Process and Queryable | Accepted | #684 |

Earlier decisions still to be recorded (correlation model, authorization responses, error-code
ownership, telemetry, health checks, event envelopes, case ownership and identity tagging) are
tracked in their own issues.

## Template

```markdown
# NNNN. Title

- **Status:** Proposed | Accepted | Superseded by NNNN
- **Date:** YYYY-MM-DD
- **Related:** #issue, #pr

## Context
What forces the decision.

## Decision
What we decided.

## Alternatives considered
Each alternative and why it was not chosen.

## Consequences
What follows, good and bad.
```

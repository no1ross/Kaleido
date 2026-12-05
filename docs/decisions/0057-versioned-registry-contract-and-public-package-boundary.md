# 0057. Versioned Registry contract and public package boundary

- **Status:** Proposed for owner review
- **Date:** 2026-11-30
- **Related:** #647, prerequisite to #642; complements the service-local route decision in [0056](0056-service-local-registry-and-direct-targets.md)

## Context

The existing Registry describes Process and Queryable capabilities using an unversioned protocol and metadata derived from .NET types and DataAnnotations. A caller in another language cannot reliably interpret every constraint, nested value or technical result, and the public wire mixes repeated service identities with CLR-derived descriptions. Registry discovery is static: the available or required steps of one *running* process come from Process results and state, not from a catalog. The open OSS Registry client also needs the registration, heartbeat, lease and status/availability messages; an authority implementation may be hosted separately later (#642).

The repository's ordinary source projects inherit private build-only analyzers, GitVersioning and SourceLink. Those references are build tooling. The new public package must have **zero dependencies for NuGet consumers**, not zero private build items.

## Decision proposed for V1

1. Put property-only, versioned Registry definitions in `Kaleido.Contracts.Registry.V1`. A standalone `Kaleido.Contracts` package declares no direct dependencies and uses the repository's normal PublicAPI baseline, XML documentation, preview versioning and release/symbol gates. Check its packed `.nuspec` for zero consumer dependencies; do not treat the build-tool reference list as a consumer dependency graph.
2. Keep the cross-language [Registry V1 specification](../registry/v1/README.md), [versioned schema](../registry/v1/registry.schema.json) and illustrative examples outside the data-only C# project. The contract descriptor identifies the Registry protocol independently of the package, service version, deployed build and snapshot revision. A future protocol version gets a separate namespace and schema.
3. Group published capabilities by exact logical service version. A process defines each possible step once and refers to it by ID from initial-step and static-relationship lists. No Registry field chooses the next step for a process instance, supplies dynamic questions or catalogs business outcomes. Queryable sources/views separately describe their query fields, parameters, result element shapes and paging.
4. Give fields portable structural and validation meanings: presence is distinct from explicit null, nested array/map/object shapes are describable, and scalar allowed values are the values consumers send. Only the explicitly supported subset is V1; numeric multiples, array uniqueness, closed objects and native-only validation rules are not advertised. Language/framework annotations are authoring inputs, not Registry rule names. At a separately reviewed adoption, Process and Queryable must enforce their effective local V1 input rules rather than retain hidden DataAnnotations validators; handler business rules and destination authorization stay separate.
5. Keep service identity separate from transport-specific routing. The HTTP V1 detail provides a method and service-local path without a physical origin or service-version URL prefix; no speculative gRPC detail is invented. Lookup targets pin a service version. Expected-but-missing services may identify any version when configured without one, while a missing lookup target must retain its pinned version.
6. Include versioned control-plane data descriptions for registration, instance health, leases, status and availability. They do not include authority storage, routing selection, backend addresses, authentication implementations or the calculations that produce those observations. The current unversioned producer/consumer wire does not change in this contract-only stage.

## Alternatives considered

- **Reuse the present unversioned Registry DTOs.** Rejected: implicit CLR semantics, repeated metadata and no contract version leave non-.NET consumers unable to interpret the same data consistently.
- **Publish arbitrary validation attributes or the entire JSON Schema vocabulary.** Rejected: a consumer cannot reproduce unsupported/native-only rules, and advertising rules a service does not enforce would be misleading.
- **Move Process-instance state, business outcomes or deployed URLs into Registry.** Rejected: each belongs to the runtime response, implementer's business logic or trusted deployment configuration respectively.
- **Exclude build-only references using a special per-project props file.** Rejected after clarification: the required boundary is the shipped package's zero consumer dependencies. Normal private tooling preserves API checks, release versioning and SourceLink without becoming public NuGet dependencies.

## Consequences

`Kaleido.Contracts` can be built and packed independently while its NuGet dependency group remains empty. The existing source projects continue speaking the old preview until the separately reviewed producer/consumer adoption work translates type/authoring metadata, uses one effective V1 input rule set for Process and Queryable validation, updates HTTP adapters and clients, and verifies actual cross-language message compatibility. The schema checks data shapes, not cross-reference integrity or business execution. No part of #642's authority extraction may claim V1 adoption merely because these data classes and example documents exist.

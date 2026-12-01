# Kaleido.Contracts

Portable, versioned data definitions for Kaleido Registry discovery and participation. `Kaleido.Contracts.Registry.V1` describes service versions, published Process steps, Queryable sources and views, value rules, logical transport bindings, Registry diagnostics and control messages. It does not execute a process, choose its next steps, validate inputs, serialize messages, authorize callers or host a Registry.

The [Registry V1 specification](../../../docs/registry/v1/README.md) defines each field's meaning and support boundary. The [versioned Registry schema](../../../docs/registry/v1/registry.schema.json) describes the message shapes. The example documents live alongside that specification; they are not packaged as runtime code.

The public C# signatures are recorded in [`.PublicAPI/PublicAPI.Unshipped.txt`](.PublicAPI/PublicAPI.Unshipped.txt) until the first stable release. This project's `.csproj` declares no direct references. Repository-wide build tools are inherited for versioning, symbols, documentation and API checks; they are private build assets, not a claim that the public NuGet package depends on them. An isolated Release pack produced an empty dependency group for `net10.0`; the release/package-consumer gate must continue checking that invariant.

A later adoption will project declarations into one effective local V1 definition and use its declared rules for both publication and Process/Queryable input validation. Today the live Registry still uses its unversioned preview contract. Dynamic `RequiredStep`, `AvailableSteps` and information requests come from Process execution results and state, not this catalog.

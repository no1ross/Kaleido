# 0055. Require .NET 10 for Kaleido runtime packages

- **Status:** Accepted
- **Date:** 2026-11-28
- **Related:** #579, #528, #578, #630; supersedes the runtime target in ADR 0035 and the net8-only dependency choice in ADR 0052

## Context

ADR 0035 chose a single `net8.0` target when the build SDK could not compile `net10.0`. ADR 0052 selected newer dependencies only where they still supported `net8.0`. The repository now builds with the .NET 10 SDK, and .NET 8 is out of support. A `net8.0` package can run on .NET 10 but selects its older ASP.NET Core and EF Core dependency lines unless a consumer overrides them. Maintaining both target frameworks would also double the runtime, dependency and package-consumer verification matrix.

The core, capability and neutral client projects are independent of HTTP, not of the .NET runtime: they use `TimeProvider`, `DateOnly` and other framework APIs and depend on one another. Targeting .NET Standard to support older runtimes would require backports across Core, Eventing and Process without an identified consumer requiring those runtimes. The Roslyn analyzers are different: they must load in compiler hosts and therefore target `netstandard2.0`.

## Decision

- All shipped runtime libraries target `net10.0` only, including the transport-neutral foundation, Process, Queryable, Registry and client contracts. Tests, compiled guide examples and benchmarks run on .NET 10. The consumer analyzer and repository-only source/test analyzers remain `netstandard2.0` for compiler-host compatibility.
- Build with a stable .NET 10 SDK and C# 14, selected by `global.json` with `latestFeature` and prereleases disabled. The SDK requirement is for contributors; consumers need a supported .NET 10 runtime (and ASP.NET Core runtime where the host uses it), not the SDK.
- Align the ASP.NET Core, EF Core, SQLite and corresponding test package families on supported .NET 10 versions. Keep other package lines at independently justified, compatible versions; do not select .NET 11-only dependencies or suppress unsupported-target warnings.
- Preserve the public API, HTTP contracts and persisted state formats unless a framework change requires an explicitly documented, tested change. The minimum runtime change is intentional and breaking: a service targeting .NET 8 or 9 must upgrade its host to .NET 10 to consume the new packages.

## Alternatives

- Retain `net8.0` only: retains an out-of-support default runtime/dependency combination despite the available .NET 10 SDK.
- Multi-target `net8.0;net10.0`: keeps old consumers working, but requires testing both package groups and their behavior, without an identified supported-runtime need for the old target.
- Target .NET Standard for neutral projects: transport neutrality does not imply older-runtime compatibility; this would add backports and conditional behavior to shared dependencies. Keep it as a separate decision if an actual older-runtime consumer appears.
- Build with .NET 11/C# 15 while targeting .NET 10: technically possible, but increases compiler/tooling requirements without a migration benefit; this upgrade keeps the existing .NET 10 SDK/C# 14 policy.

## Consequences

Clean package consumers and CI run on .NET 10. Older services must update their target, SDK/tooling and deployed runtime, and review ASP.NET Core/EF Core behavior before updating Kaleido packages. The analyzer-only package remains usable in supported compiler hosts; it does not promise a .NET Standard runtime library. ADRs 0035 and 0052 remain historical records of their earlier target/dependency choices; their support-window and dependency-risk reasoning still informs future decisions.

# Versioning, compatibility and support

Kaleido is in **pre-1.0 preview**. This page states what holds during the preview and what is
decided at 1.0. Nothing here promises a support period or a date.

## Versions

- Package versions come from [`version.json`](../version.json)
  ([Nerdbank.GitVersioning](https://github.com/dotnet/Nerdbank.GitVersioning)): `1.0.0-preview.{height}`,
  where the height is the number of commits since the version was last changed. All shipped
  packages in one release share one version. Only master and
  `v*` tags build that public version; any other branch adds the commit (`-g<commit>`), so a package
  packed from a topic branch is never mistaken for a published one (#526).
- **Registry contract versions are separate from package versions.** `Kaleido.Contracts.Registry.V1` identifies the V1 Registry protocol, while `Kaleido.Contracts` carries the release's normal NuGet package version. Its public package has zero consumer dependencies despite inheriting private build-only analyzer/versioning/SourceLink tooling. V1 is the live Registry HTTP and gRPC wire contract ([versioned specification](registry/v1/README.md)); a later V2 needs its own explicit contract path.
- **A service's Registry build label is not the Kaleido package version.** `ServiceName + ServiceVersion` identifies its logical route and Process-state scope. An opted-in publisher's `BuildVersion` comes from the **service application's** entry-assembly Product/AssemblyInformationalVersion before `+commit` metadata (e.g. `1.0.0-preview.616`), even when its compatible `ServiceVersion` stays fixed ([ADR 0045](decisions/0045-registry-publication-build-identity-and-snapshot-versions.md)). Registry snapshot versions and HTTP weak ETags are separate opaque change tokens, never version numbers.
- **The packages move together.** Each package depends on its sibling Kaleido packages at exactly
  its own version (`[x.y.z]`, #431): the transports, the client and the MCP adapter use core's
  internal seams (`InternalsVisibleTo`), which the public API baseline does not cover, so a mixed set
  (for example `Kaleido 1.0.1` with `Kaleido.Http 1.0.0`) would fail at run time. NuGet refuses that
  combination at restore instead; upgrade all the Kaleido packages a project references together.
- The release workflow publishes every run to the repository's GitHub Packages feed, and each tagged
  version (preview or stable) also to nuget.org ([`RELEASING.md`](RELEASING.md)); what changed is
  in [`CHANGELOG.md`](../CHANGELOG.md).
- From 1.0 the packages follow [Semantic Versioning](https://semver.org): a breaking change to the
  public API, the HTTP wire contracts, the error codes or the telemetry names needs a new major
  version.

## During the preview

- **Any preview may contain breaking changes**: public types, wire contracts, error codes,
  configuration keys and telemetry names can change while the public contract is refined.
- A breaking change is named in its pull request and its commit message (a "Breaking changes"
  section), so it can be found before updating.
- There is no deprecation period: an API is changed or removed in the preview that changes it.
- Only the latest preview receives fixes ([security policy](../.github/SECURITY.md)).

Use previews for evaluation and experimentation, not as a compatibility or production-readiness
commitment.

## The public API baseline

Each package records its public API in two files in its project's `.PublicAPI` folder (`Microsoft.CodeAnalysis.PublicApiAnalyzers`, #313):

| File | Holds |
| --- | --- |
| `PublicAPI.Shipped.txt` | the API of the released versions (empty until 1.0) |
| `PublicAPI.Unshipped.txt` | what changed since the last release (during the preview, the whole API) |

- A public type or member that is added, changed or removed without its line fails the build
  (RS0016 for an unrecorded addition, RS0017 for a recorded member that no longer exists). So every
  public API change is a visible diff of `PublicAPI.Unshipped.txt` in its pull request.
- The IDE's code fix for RS0016 writes the line; `dotnet format analyzers <project> --diagnostics RS0016`
  does it for a whole project.
- Several overloads with optional parameters are rejected (RS0026/RS0027), since adding a parameter
  later would break compiled callers: one overload takes the optional parameters.
- **At each stable release (1.0 and later)** the `Unshipped` lines move to `Shipped`
  ([releasing](RELEASING.md)). A preview release moves nothing: during the preview `Unshipped`
  holds the whole API and `Shipped` stays empty, so the first move is the 1.0 release.
- **After 1.0 ships**, package validation (`EnablePackageValidation`) compares each package with the
  released 1.0 package, so a binary-breaking change in a 1.x is caught at pack time.

## Runtime

- The runtime packages target **`net10.0` only** ([ADR 0055](decisions/0055-net10-only-runtime-target.md), #579): services must target .NET 10 or later, with a supported runtime installed. `Kaleido.Server`, `Kaleido.Http.Server`, `Kaleido.Queryable.Http.Server`, `Kaleido.Registry.Http.Server` and `Kaleido.Mcp` need ASP.NET Core (`Microsoft.AspNetCore.App`). The separate compiler-hosted analyzer package targets `netstandard2.0`, not an older Kaleido runtime.
- The repository builds with the **.NET 10 SDK** pinned in [`global.json`](../global.json) (#578) and C# 14. The SDK is a contributor requirement; framework-dependent deployments need a .NET 10 runtime and, where applicable, an ASP.NET Core runtime. CI builds and runs tests on .NET 10.
- Changing the target framework, or adding an older target, is a maintainer decision recorded in an issue.

### Support window

Kaleido supports a runtime while Microsoft does ([ADR 0055](decisions/0055-net10-only-runtime-target.md), #579). Microsoft's [.NET support policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core) ended support for .NET 8 and .NET 9 on **10 November 2026**. Current Kaleido runtime packages require .NET 10 or later; earlier releases that targeted `net8.0` are historical and do not make an unsupported runtime secure.

The ASP.NET Core, EF Core and SQLite packages now use compatible .NET 10 lines, alongside Microsoft.Extensions 10.x. Update all Kaleido packages together (they have exact sibling versions), target and deploy a supported .NET 10 runtime, and check host authentication, HTTP serialization and EF Core query behavior when upgrading from an earlier preview. Do not select .NET 11-only dependency versions for a .NET 10 host or suppress target-support warnings. ADR 0035 and ADR 0052 describe the earlier `net8.0` decision, not the current runtime minimum.

### Deployment modes

| Publish mode | 1.0 |
| --- | --- |
| Framework-dependent or self-contained (JIT) | Supported |
| Trimmed (`PublishTrimmed`) | **Not supported** |
| NativeAOT (`PublishAot`) | **Not supported** |

Kaleido discovers steps, handlers, sources and views by scanning the configured assemblies, and it
dispatches to them, maps their endpoints, serializes their types and validates their inputs by
reflection (generic methods closed at run time, reflection-based JSON and DataAnnotations, expression
trees for queries). Trimming removes types that are only reached that way, and NativeAOT cannot
create those generic instantiations at run time. The packages are not marked `IsTrimmable` or
`IsAotCompatible`, carry no trimming annotations, and no publish test covers either mode (#449).
Supporting them would take compile-time generation of the registration, dispatch, endpoints and JSON
contracts: a new feature, which a later version could add as an opt-in without breaking the
reflection path.

## Decided at 1.0

The 1.0 contract freeze ([#241](https://github.com/no1ross/Kaleido/issues/241)) decides:

- which APIs and contracts are covered by the compatibility promise;
- the deprecation rule for 1.x (how long an `[Obsolete]` member stays before removal);
- the supported runtimes and how long each is supported ([support window](#support-window), ADR 0035).

At 1.0 the public API baselines (`PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt`) and the consumer
analyzer rules (`KAL2xxx`, to `AnalyzerReleases.Shipped.md`) are moved, so later changes to them are
recorded per release ([`tools/analyzers/README.md`](../tools/analyzers/README.md#rule-inventory-and-release-tracking)).
What those baselines hold is reviewed type by type in [ADR 0032](decisions/0032-public-api-at-1-0.md), kept current by every change to the public API until the release.

Until then, this page is the policy.

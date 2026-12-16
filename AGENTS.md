# Kaleido contributor guide

For #585, read the [architecture map](./docs/architecture/README.md), then the changed project's README and scoped AGENTS.md. Follow [`docs/CONVENTIONS.md`](./docs/CONVENTIONS.md) and keep this file under 16,000 bytes (#455).

## Build and test commands

### SDK and target framework

- **Building Kaleido needs the .NET 10 SDK** (`global.json`: 10.0.403, `rollForward: latestFeature`; C# 14). SDK lookup uses the running `dotnet` first, then `C:\dotnet` for zip-installed SDKs (#578). This is a contributor requirement.
- **Runtime packages target `net10.0` only** (`Directory.Build.props`, #579, ADR 0055); consumer apps need a supported .NET 10 runtime. Compiler-hosted analyzers remain `netstandard2.0`.

### Build and run tests

```text
dotnet build Kaleido.slnx
./tools/test/Run-Tests.ps1                              # Debug; -Configuration Release to match CI
```

Test projects use xUnit v3 on **Microsoft Testing Platform (MTP) v2**: each test project is an executable, and `global.json` runs `dotnet test` on MTP (`dotnet test --solution Kaleido.slnx`). The gate is the script: it runs every built test project and prints one summary, with the checks below (CI and the release workflow run the same script). A project that fails prints its full output; one that runs no test fails too. To run a single project, run its assembly: `dotnet tests/<Project>/bin/Debug/net10.0/<Project>.dll` (MTP options such as `--filter-class` go after it). A project that fails to run or reports zero tests: see [stale build output](./docs/CONVENTIONS.md#when-a-test-project-fails-to-run-or-reports-zero-tests).

### Per-commit quality gate

Every commit must pass this gate on its own. A later commit fixing an earlier one doesn't count.

1. **Fresh build:** `dotnet build Kaleido.slnx --no-incremental` → **0 errors, 0 warnings**.
2. **All tests pass:** `./tools/test/Run-Tests.ps1` → `Passed!`, 0 failed, with a non-zero test count. The script itself refuses a test project missing from `Kaleido.slnx`, a stale or missing build output (it runs each project's evaluated `TargetPath`), a run without a summary and a project that ran no tests (#437); `tools/test/Test-RunTests.ps1` tests those rules (CI runs it).
3. **Record the result in the commit message body**, e.g. `Gate: build 0 errors / 0 warnings; tests 2981 passed`.

**Architecture migration #585 exception:** while lower-level projects are being extracted, unmigrated dependents may temporarily fail. For each migration commit, build the active production project, its associated test project(s), and already-migrated dependencies with 0 warnings; run their tests, affected functional tests and applicable analyzer/documentation checks. Record those exact results and any temporarily broken dependents in the commit. Do not disable rules or delete tests. Restore the full gate above and all CI checks before the migration PR is complete.

**Warnings fail the build in every area (#406)** - `src/`, `tools/` and `tests/`, IDE code-style rules included - so the "0 warnings" gate is enforced, not only observed.

CI (`build.yml`) also checks, and you run before committing:

- whitespace and final newlines: `dotnet format whitespace --folder --include src/ tools/ tests/ docs/ --exclude '**/obj/**' '**/bin/**' --verify-no-changes` (drop `--verify-no-changes` to fix) (#462);
- docs symbols: `python3 tools/docs/check-doc-symbols.py` (ADRs are historical; intentional non-symbols need a reason in the script's `ALLOWED` list);
- local Markdown links and fragments: `python3 tools/docs/check-local-links.py`; self-test: `python3 tools/docs/test-check-local-links.py` (use `python` on Windows);
- every public error code is raised in `src/` and listed in `docs/ERROR_CODES.md` (no more, no less): `python3 tools/docs/check-error-codes.py` (#518);
- every `AGENTS.md` is under 16,000 bytes: `python3 tools/docs/check-agents-size.py` (#455);
- repository text encoding: `python3 tools/docs/check-repository-encoding.py`; self-test: `python3 tools/docs/test-check-repository-encoding.py`;
- the packed release set works in a clean host: after a Release build, pack to a fresh subfolder of `artifacts/` and run `./tools/packaging/Test-PackageConsumer.ps1 -Packages <folder>` and `./tools/packaging/Test-PackageConsumer.Tests.ps1 -Packages <folder>` (do not mix older packages in the feed; CI's `-RequireDeterministic` needs PowerShell 7);
- merged line coverage of the shipped `src/` assemblies, at least 97.5% on exact counts; authored classes below the 97% goal produce warnings ([build details](./docs/CONVENTIONS.md#build-details)).

## Project boundaries

Project READMEs explain behavior, the [architecture map](./docs/architecture/README.md) explains design, and scoped AGENTS files preserve local invariants. This table states owners, not type lists.

| Project | Owns | Does not own |
| --- | --- | --- |
| [`Kaleido`](./src/Core/Kaleido/README.md) | foundation: identity, shared metadata, correlation and options binding | Eventing/outbox, capability runtimes, provider choice, transport |
| [`Kaleido.Contracts`](./src/Core/Kaleido.Contracts/README.md) | dependency-free public Registry V1 data definitions | Registry producer, validation engine, transport adapter, runtime state |
| [`Kaleido.Eventing`](./src/Events/Kaleido.Eventing/README.md) | generic event envelope, redaction, writer, outbox store/relay and health | Process/Queryable event payloads or a transport; placement temporary (#592) |
| [Process](./src/Capabilities/Process/Kaleido.Process/README.md), [Hosting](./src/Capabilities/Process/Kaleido.Process.Hosting/README.md), [Client](./src/Capabilities/Process/Kaleido.Process.Client/README.md) | neutral runtime; HTTP endpoint bindings and outbound calls | Queryable, Registry authority |
| [Queryable](./src/Capabilities/Queryable/Kaleido.Queryable/README.md), [Hosting](./src/Capabilities/Queryable/Kaleido.Queryable.Hosting/README.md), [Client](./src/Capabilities/Queryable/Kaleido.Queryable.Client/README.md) | neutral runtime; HTTP source/view bindings and outbound calls | Process, Registry authority |
| [`Kaleido.Server`](./src/Transports/Kaleido.Server/README.md) | neutral authorization mode/default | ASP.NET, Registry client, runtime logic |
| [`Kaleido.Transport.Contracts`](./src/Transports/Kaleido.Transport.Contracts/README.md) | data-only shared JSON requests, headers, errors and fixed routes | ASP.NET, client pipeline, capability runtime |
| [`Kaleido.Transport.AspNet`](./src/Transports/Kaleido.Transport.AspNet/README.md) | generic ASP.NET filters and caller handling | Registry wiring, capability execution |
| [Hosting](./src/Composed/Hosts/Kaleido.Hosting/README.md), [ASP.NET](./src/Composed/Hosts/Kaleido.Hosting.AspNet/README.md) | neutral capability composition; explicit HTTP service host | implicit stores, Registry authority or client registration |
| [`Kaleido.Clients`](./src/Composed/Libraries/Kaleido.Clients/README.md) | neutral outbound contracts and explicit HTTP `AddClients()` bundle | host authority or runtime |
| [`Kaleido.Transport.Client`](./src/Transports/Kaleido.Transport.Client/README.md) | direct targets, outbound pipeline, credential guard and safe reads | Registry URLs, capability routing, Process idempotency |
| [`Kaleido.Mcp`](./src/Mcp/Mcp/README.md) | caller-filtered MCP tools, forms, schemas and invocation | transport or client internals |
| [`Kaleido.Registry`](./src/Capabilities/Registry/Kaleido.Registry/README.md) | local V1 composition and validation | public data DTOs, authority, ASP.NET |
| [Registry.Server](./src/Capabilities/Registry/Kaleido.Registry.Server/README.md), [Client](./src/Capabilities/Registry/Kaleido.Registry.Client/README.md) | neutral authority state; explicit participation and HTTP calls | capability runtime or ASP.NET |
| [Registry.Hosting](./src/Capabilities/Registry/Kaleido.Registry.Hosting/README.md), [Router](./src/Capabilities/Registry/Kaleido.Registry.Router/README.md) | local/authority HTTP; optional YARP | stores, outbound calls |
| [`Kaleido.Observability.OpenTelemetry`](./src/Observability/Observability.OpenTelemetry/README.md) | OpenTelemetry wiring | instrumentation emitted by core |
| [`Kaleido.Provider.SQLite`](./src/Providers/Kaleido.Provider.SQLite/README.md) | local reference stores | multi-node use |
| [`Kaleido.Provider.MongoDB`](./src/Providers/Kaleido.Provider.MongoDB/README.md) | replica-set stores | implicit selection or cache |
| [`Kaleido.Provider.Redis`](./src/Providers/Kaleido.Provider.Redis/README.md) | derived central cache | authority or direct clients |

## General contributor rules

- **Kaleido never makes business decisions** ([ADR 0001](./docs/decisions/0001-process-engine-not-decision-maker.md)). It applies declared structural rules and records outcomes; case access, questions, decisions and wording belong to implementers. Capabilities are mechanisms, never content.
- Keep concerns in the correct project.
- `Kaleido` (core) should remain free of transport-specific behavior.
- `Kaleido.Transport.AspNet` should adapt and publish; it should not reimplement runtime logic.
- The old `Kaleido.Platform` and mixed `Kaleido.Client` contracts have been retired; do not reintroduce their project dependencies or URL-bearing Process response shapes.
- Keep transport layers thin.
- Prefer explicit registration and discoverability over hidden behavior.
- In #585 each processed owner updates its README, focused architecture and scoped AGENTS before commit; `docs/architecture/` is the sole architecture home. Use scoped `.editorconfig` only for area-specific differences and prefer source analyzers for dependencies (#591). Do not add placeholder transports merely to populate folders; the removed gRPC implementation is not a compatibility layer.
- When you change contracts or metadata semantics, review the downstream docs and tests for the affected area.
- Define response semantics before choosing a serialization format: keep distinct message streams separate and represent an empty collection consistently across transports. Options control which messages adapters populate, not JSON-specific field presence.

## Coding conventions

In [`docs/CONVENTIONS.md`](./docs/CONVENTIONS.md); read the section before changing code it covers:

- [Public API documentation](./docs/CONVENTIONS.md#public-api-documentation) - strong XML docs on every public member; every API change in `PublicAPI.Unshipped.txt` and ADR 0032.
- [Primary constructors](./docs/CONVENTIONS.md#primary-constructors) and [nullable suppression](./docs/CONVENTIONS.md#nullable-suppression-operators) - when to convert; no `!`.
- [Log levels](./docs/CONVENTIONS.md#log-levels) - Information is boundary signals only; caller errors are never Error.
- [Exception handling](./docs/CONVENTIONS.md#exception-handling) - Kaleido exceptions only; error codes owned by their area.
- [OperationCanceledException and observability](./docs/CONVENTIONS.md#operationcanceledexception-and-observability) - one signal per cancellation.
- [Time](./docs/CONVENTIONS.md#time) - `TimeProvider` where behavior depends on time, not for tests (KAL0021).
- [Records](./docs/CONVENTIONS.md#record-conversion), [collection expressions](./docs/CONVENTIONS.md#collection-expressions), [using statements](./docs/CONVENTIONS.md#using-statements).

## For code generators

- Start with the [architecture map](./docs/architecture/README.md); use [Process authoring](./docs/architecture/capabilities/process-authoring.md) or [Queryable authoring](./docs/architecture/capabilities/queryable-authoring.md) for consumer declarations and [implementation boundaries](./docs/architecture/implementation.md) for framework exceptions, DI and async rules.
- The vocabulary is: **Processor** = owns/executes steps; **Process** = one executing instance. See [principles and terminology](./docs/architecture/principles.md).
- `docs/ANALYZERS.md` has one section per audience, each listing its rules
  and what they prevent:
  - consumer `KAL2xxx` rules, for code that uses Kaleido (services, samples);
  - source `KAL0xxx` rules, for framework code in `src/`;
  - test `KAL1xxx` rules, for `tests/`.

  Generate compliant code; never suppress KAL rules.
- Correlation invariants (one RequestId per request, echo-or-generate,
  automatic outbound propagation) are in [`docs/architecture/correlation.md`](./docs/architecture/correlation.md).

## Tracking work discovered mid-item

GitHub Issues in `no1ross/Kaleido` are the system of record for active and historical work. At the start of a session, read the relevant open Issue and its linked Issues/PRs; do not use old review documents or private plans as status trackers. Every new change needs an Issue and a corresponding PR. Include `Fixes #N` in new commit messages and PR bodies for the Issue(s) the change resolves.

**Write done criteria in the Issue before starting work.** Anything outside those criteria is a discovered item.

**PR size: few, large PRs.** Each PR has a full CI, Sonar and CodeQL cycle and a review, so many small PRs cost more time than they save. Group a work package (for example, a whole analyzer rule family across all projects, or a feature with its docs and tests) into one PR:

- One PR per work package, not one per project, file or rule. One PR may resolve several Issues (`Fixes #A`, `Fixes #B`).
- No stacked PRs that must merge in a set order; branch from `master`.
- Keep a large PR reviewable: separate commits per step, and a PR description with one section per topic (what changed and why).
- Verification does not shrink with the PR count: build with 0 warnings and all tests before every commit, Sonar and CodeQL green on the PR.

When something new surfaces while working an Issue:

- Create a separate Issue **before** discussing a fix, and link it to the discovery Issue. Record its context, done criteria and relation rather than silently widening the current PR.
- Classify the relation; never dismiss it as "unrelated":
  - `requires`: add a GitHub sub-issue; the parent cannot close until it is resolved
  - `should`: link a related Issue to consider alongside the parent, but do not block it
  - `separate`: link a related Issue for independent scheduling
- **Scope gate:** ask "do the current Issue's done criteria require this?"
  - Yes → `requires`; do it now.
  - No → log it (`should` / `separate`) and **default to deferring** it to a future PR. Pulling it in requires an explicit decision.
- Propose the minimal fix that meets the done criteria first; offer broader redesigns as separate Issues.
- Timebox discovery: if a side thread grows after a couple of exchanges, stop and record what is known in the linked Issue.
- Before completing a PR, list open related and sub-issues in its summary; do not close a parent while a required sub-issue remains open.

## Documentation rules

- Root docs should explain how the projects fit together.
- Project READMEs should explain what lives in that project specifically.
- Contributor guides should focus on invariants, boundaries, and what not to change casually.
- Framework-shaping decisions (contracts, boundaries, principles) get a decision record in [`docs/decisions/`](./docs/decisions/README.md): numbered, never rewritten, superseded by a new record when they change, and linked to their issues/PRs.

## How to navigate the repo

Start with the [architecture map](./docs/architecture/README.md) and the touched project's README (linked in [project boundaries](#project-boundaries)). Read [`src/AGENTS.md`](./src/AGENTS.md) for production rules, [`tests/AGENTS.md`](./tests/AGENTS.md) for testing and [`docs/ANALYZERS.md`](./docs/ANALYZERS.md) for enforced rules. Consumer examples are in the [guide](./docs/guide/README.md); support/release policy is in [`docs/VERSIONING.md`](./docs/VERSIONING.md).

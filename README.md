<p align="center">
  <img src="docs/assets/kaleido-readme-banner.png" alt="Kaleido - Typed. Discoverable. Stateful." width="100%" />
</p>

<p align="center">
  <strong>Build business services that describe their capabilities, execute their actions, and tell applications and AI how to continue.</strong>
</p>

<p align="center">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-framework-512BD4?style=flat-square" />
  <img alt="Status: preview" src="https://img.shields.io/badge/status-preview-8B5CF6?style=flat-square" />
  <a href="LICENSE"><img alt="License: Apache 2.0" src="https://img.shields.io/badge/license-Apache--2.0-19A974?style=flat-square" /></a>
  <img alt="Machine discoverable" src="https://img.shields.io/badge/capabilities-machine--discoverable-3182F6?style=flat-square" />
  <a href="src/Mcp/Mcp/README.md"><img alt="AI interface: MCP" src="https://img.shields.io/badge/AI%20interface-MCP-3182F6?style=flat-square" /></a>
</p>

<p align="center">
  <a href="https://github.com/no1ross/Kaleido/actions/workflows/build.yml"><img alt="Build" src="https://img.shields.io/github/actions/workflow/status/no1ross/Kaleido/build.yml?branch=master&amp;style=flat-square&amp;label=build" /></a>
  <a href="https://github.com/no1ross/Kaleido/actions/workflows/codeql.yml"><img alt="CodeQL" src="https://img.shields.io/github/actions/workflow/status/no1ross/Kaleido/codeql.yml?branch=master&amp;style=flat-square&amp;label=CodeQL" /></a>
  <a href="https://sonarcloud.io/summary/new_code?id=no1ross_Kaleido"><img alt="Quality gate" src="https://img.shields.io/sonar/quality_gate/no1ross_Kaleido?server=https%3A%2F%2Fsonarcloud.io&amp;style=flat-square&amp;label=quality%20gate" /></a>
  <a href="https://sonarcloud.io/component_measures?id=no1ross_Kaleido&amp;metric=coverage"><img alt="Coverage" src="https://img.shields.io/sonar/coverage/no1ross_Kaleido?server=https%3A%2F%2Fsonarcloud.io&amp;style=flat-square" /></a>
</p>

> [!IMPORTANT]
> Kaleido is under active pre-1.0 development. APIs and package boundaries may change while the public contract is refined. Use the preview for evaluation and experimentation, not as a stable compatibility or production-readiness commitment. It has one maintainer today ([maintainers](.github/MAINTAINERS.md)).

## What is Kaleido?

**Kaleido is a code-first .NET framework for building business services as discoverable queries and executable, stateful steps.**

You implement the business behavior. Kaleido describes the capabilities, validates their declared inputs and process rules, runs the business handlers, records process progress, and returns what can happen next.

Each service exposes its own capabilities and local `GET /registry` over HTTP; any number of known Process/Queryable services can run without a central registry, gateway, router or account. A purpose-built application or orchestration/API backend can connect to explicit `(ServiceName, ServiceVersion, BaseUrl origin)` targets. It reads each target's local Registry using service credentials, then invokes its published relative Process/Queryable paths as the actual caller, pinning Process versions and hand-offs. This framework does not ship a generic browser UI or YARP host.

For agent integrations, the current preview **Model Context Protocol (MCP)** adapter is an optional, separate central-discovery recipe: it can present tools, schemas, instructions, lookup details and continuation guidance. Central participation is not a prerequisite for HTTP services or direct-target backends.

| Building block | Purpose | Example |
| --- | --- | --- |
| **Queryable** | Publish business information through typed, searchable sources and views. | Find a member or provider. |
| **Process** | Execute business actions with validation, dependencies, availability rules, and resumable state. | Capture a member, select a provider, or submit a request. |
| **Registry** | Describe the available capabilities, their inputs, constraints, relationships, and routes. | Supply discovery metadata for applications and MCP tools for AI. |

**It describes the work. It also runs the work.** Kaleido is not just an API catalog, and it is not an AI model. Its core runtime remains independent of the optional HTTP and MCP adapters.

### What it is for, and what it is not

**Kaleido is for** a contract-first process and query layer over the systems of record you already run: one definition of each business action and query, used the same way by screens, integrations and AI agents. It modernizes the experience over systems that cannot be replaced yet.

| Kaleido is not | Instead |
| --- | --- |
| A general workflow or orchestration engine | No timers, scheduled waits, sagas or compensation. A process moves when a consumer runs its next step; long-running orchestration stays with a dedicated engine. |
| A system of record | Kaleido keeps the process state (progress, pending questions, who ran what). Business data stays in your systems, behind your handlers and sources. |
| A decision maker | Your handlers decide; Kaleido applies the rules you declare ([ADR 0001](docs/decisions/0001-process-engine-not-decision-maker.md)). |

**Compatibility promise.** During the 1.0 preview any release may break the public API, the wire contracts, error codes or configuration; each break is named in its pull request and the [changelog](CHANGELOG.md), and the public API is recorded so no change goes unnoticed. From 1.0 the packages follow Semantic Versioning: a breaking change to the public API, the HTTP wire contracts, the error codes or the telemetry names needs a new major version. Details: [Versioning, compatibility and support](docs/VERSIONING.md).

## Why Kaleido?

A business process should not have to be implemented again inside every screen, integration, or conversational agent. When both a service and an agent maintain the workflow, a business change requires coordinated implementation, testing, and releases across teams.

Kaleido keeps the business action and process definition in the service. Consumers receive the information needed to use it rather than maintaining another product-specific workflow.

- **Describe once, expose consistently.** Ordinary .NET types and metadata describe queries, actions, inputs, validation constraints, and lookup relationships.
- **Keep progress in the process.** A process identifier and recorded state support continuation without relying on a screen sequence or reconstructing progress from chat history.
- **Make AI a first-class consumer.** The optional preview MCP adapter derives its interface from the same capabilities used by other applications, rather than a parallel implementation of the business; its current reader recipe uses central discovery.
- **Keep business ownership explicit.** Handlers own domain behavior and decisions. Kaleido supplies execution mechanisms and applies the rules you declare.
- **Adopt the parts you need.** HTTP, remote clients, MCP, persistence, and OpenTelemetry remain separate integrations around the core runtime.

### Why the project was started

Kaleido began as a working demonstration of a step concept that years of verbal explanation had not made clear: what an action requires, what it does, and how the process continues. That same explicit model now makes the business usable through AI.

## How it works

### Define the action in the service

A step is a **business action, not a screen or a chat turn**. Its declaration describes the action and its inputs; a separate handler implements what the action does.

This excerpt from the [PriorAuth sample](https://github.com/no1ross/Kaleido-Samples-PriorAuth) shows where the interaction information starts. Namespace imports and the enrollment and date inputs are omitted; this is not the complete class or a runnable service.

```csharp
[ProcessStep(
    DisplayName = "Intake - Capture Member",
    Description = "Records member information against the intake session for auditing and correlation.")]
[AvailableAfter<ValidateMemberStep>]
public sealed record CaptureMemberStep : IProcessStep
{
    [Required]
    [Description("The validated member: the same Member Search result the caller picked for Validate Member.")]
    [Display(
        Name = "Member",
        Prompt = "What is the member's ID, first and last name, and date of birth?")]
    [Lookup(
        Service = "member",
        Source = nameof(MemberQueryContextSource),
        View = nameof(MemberSearchViewSource),
        Field = "MemberId",
        Display = ["DisplayName", "DateOfBirth", "MemberNumber",
                   "PlanName", "EffectiveDate", "TerminationDate"])]
    public required Guid MemberId { get; init; }

    // MemberEnrollmentId and DateOfService are omitted from this excerpt.
}
```

| Declaration | Meaning |
| --- | --- |
| `ProcessStep` | Describes the action and its purpose; the type's name is its identity. |
| `AvailableAfter<ValidateMemberStep>` | Makes completion of validation an availability condition; it does not automatically execute this step or make it the required next step. |
| `Required` and the property type | Declare required input and its shape. |
| `Display` / `Description` | Supply the input's label, prompt, and explanation. |
| `Lookup` | Identifies the query and result field supplying the value, plus the fields used to help a person recognize the record. |

**This is service code, not agent code.** Kaleido publishes the registered metadata as tool descriptions and schemas; the agent does not read this C# file. The business handler still performs the action and validates its meaning. Descriptions and lookup guidance do not replace those checks.

### Execute and return the next work

After the application's queries, steps, and handlers are registered, a normal step execution follows this lifecycle:

1. **Load context.** Create a process for an initial step or reload an existing process by its identifier.
2. **Check the request.** Validate the inputs and check the declared process relationships against recorded progress.
3. **Run the handler.** Invoke the application's business implementation.
4. **Record progress.** Save the outcome and updated framework process state.
5. **Return continuation.** Explain what happened and what work is required, available, or waiting for information.

The response can require a step, offer available choices, request information, or signal a handoff. The consumer follows that current guidance, not a fixed screen sequence.

Kaleido is a [process engine, not a decision maker](docs/decisions/0001-process-engine-not-decision-maker.md): business policy and handler outcomes remain in your code; the framework applies declared rules rather than choosing a business path for the user.

## AI-native through MCP

**Connect the agent. Kaleido supplies the product-specific operating context.**

In the optional current preview recipe, [`Kaleido.Mcp`](src/Mcp/Mcp/README.md) translates the caller-visible central Registry into tools and input schemas. It has not moved to a separate or paid package. Descriptions and lookups explain how to supply inputs; results describe how to continue.

When more information is needed, the service supplies an [information request](docs/architecture/capabilities/information-requests.md). The adapter presents forms where supported or returns guidance for the agent to ask the user. The business owns the questions and the meaning of the answers.

### Details arrive when they are needed

The initial tool list does not have to enumerate the entire workflow. In **FrontDoor** listing mode, the starting catalog exposes entry capabilities and helpers. Subsequent `next` responses can describe additional actions, their inputs and lookups, and how to invoke them through `call_tool`.

For example, validation can return Capture Member in `next.required`, with its invocation details, even though it was not on the starting tool list. The process supplies the interface needed to continue as it runs.

The agent needs generic MCP/tool-use support, not a separately implemented product workflow. Kaleido does not provide model inference, train the agent, or guarantee every model's behavior.

## Change workflows and add products without a second agent project

### Change the service, not a duplicate workflow inside the agent

Change a question, step relationship, or continuation within the supported contracts, and the service supplies the updated information. A generic agent integration does not need a matching product-workflow implementation change.

That removes a duplicate implementation and a cross-team release dependency, not the responsibility to test the changed experience.

### Add a service without a shared control plane

Deploy another Process/Queryable service and give your purpose-built orchestration/API backend its explicit service name, version and BaseUrl origin. It can read that service's local Registry using service credentials, then execute the published relative paths with the real caller's identity. Pin a Process to its version, including a hand-off target's version, rather than silently changing it to a newer deployment. The backend owns its target list, authorization and application workflow; Kaleido ships no central router or generic browser UI for it.

For the **optional current MCP preview**, a separate reader host instead uses central Registry participation for its caller-visible tool list. Adding a product to that setup requires publishing it to the central authority and configuring the gateway's versioned destinations and access rules. The agent need not gain a product-specific workflow, but this is not required for direct-target services.

## Quick start

Reference the relevant projects, or matching preview packages from your available package feed. The examples below show host registration, not a complete business application; add the appropriate namespace imports and your own query, step, and handler implementations.

> [!WARNING]
> These examples are for local evaluation and explicitly disable capability authorization. Do not expose them as production services. Configure host authentication, capability authorization, and record-level access for your deployment. An authenticated MCP host also needs a handler that exchanges the caller's token for downstream calls.

### Publish a business service over HTTP

> [!NOTE]
> This local-evaluation registration follows the [compiled getting-started service](docs/guide/getting-started.md). The explicit in-memory provider does not survive a restart; use a durable provider and host authentication/authorization for a real deployment. `AddProcess()` and `AddQueryable()` alone do not make central network calls.

Run this service directly for local evaluation: no gateway, central Registry host or `Kaleido:BaseUrl` is needed. Its own `GET /registry`, `/processes/...` and `/queryable/...` routes are local to its origin. See the [compiled getting-started guide](docs/guide/getting-started.md#4-publish-it-over-http) for requests against this host.

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddKaleido(builder.Configuration, new()
    {
        ServiceName = "orders",
        ServiceVersion = "1",
        Assemblies = [typeof(Program).Assembly],
    })
    .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } }) // Local evaluation only; installs the outbox writer and HTTP adapters.
    .AddInMemoryProviders(); // Local evaluation only: state, outbox and replay are lost on restart.

var app = builder.Build();

app.MapKaleido();

app.Run();
```

`AddKaleido()` installs only the shared baseline. `AddHttpHosting()` discovers Process/Queryable capabilities and registers Eventing, HTTP adapters and this service's caller-filtered local `GET /registry` in one call; `MapKaleido()` maps those routes after the host is built. The local Registry stays available whether or not the service later opts into central participation. `AddHttpClients()` defaults to direct known targets without central Registry participation; a purpose-built backend configures each target's `(ServiceName, ServiceVersion, BaseUrl origin)`, reads its local Registry with service credentials and invokes its published relative paths as the actual caller. `AddRegistryHttpParticipation()` is a **real, optional central client** still in the OSS packages: it uses the configured gateway `Kaleido:BaseUrl` and credentials to register/read centrally only when explicitly added. Neither local hosting nor outbound clients implicitly start a central authority. `ServiceVersion` is required for service identity and Process pinning.

`AddGrpcHosting()` and `MapKaleidoGrpc()` install real service-local Process, Queryable and Registry protobuf RPCs without adding an HTTP adapter or selecting a store. A dual service calls `AddHttpHosting()` followed by `AddGrpcHosting()` and maps both on one ASP.NET host, sharing Registry V1 definitions, authorization and Process state. The host supplies an app-only local Registry reader policy and configures HTTP/2 or TLS/ALPN. `AddGrpcClients(appReaderChannelFactory, callerChannelFactory)` uses configured direct targets with separate service and caller credential paths; after explicit `AddRegistryGrpcParticipation()`, use the single caller-channel overload for central hydration. These clients use only the selected gRPC transport, with bounded same-protocol retries and no HTTP fallback. The three capability-owned `.proto` files ship in their respective gRPC packages for non-.NET clients; see [deployment](docs/guide/deployment.md).

`Assemblies` is required even for client-only hosts. A missing or empty list fails at `AddKaleido()` with `missing_assembly`; there is no implicit calling-assembly scan.

### Expose registered services through an MCP host

This is an **optional central-discovery setup for the current preview MCP adapter**, not part of the direct-service quick start. Run a separate central Registry host and gateway. In a **separate MCP host**, point `Kaleido:BaseUrl` at that gateway, which maps `/registry` to the registry host and the published capability routes to their deployed services. The MCP host needs no per-service client list:

```json
{
  "Kaleido": {
    "BaseUrl": "https://gateway.internal/",
    "OnBehalfOfCalls": "Exchange"
  }
}
```

A reader-only MCP host uses the same hydrated Registry and explicit Process/Queryable clients as other participants. It publishes no empty local capability service. The host authenticates MCP callers and supplies an exchanged credential for each caller's downstream request:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAuthentication().AddJwtBearer();
builder.Services.AddAuthorization();

builder.Services
    .AddKaleido(builder.Configuration, new()
    {
        ServiceName = "mcp-reader",
        ServiceVersion = "1",
        Assemblies = [typeof(Program).Assembly],
        TypeFilter = _ => false,
    })
    .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
    .AddHttp()
    .AddKaleidoClientHandler<TokenExchangeHandler>()
    .AddRegistryHttpParticipation(new() { OnBehalfOfCalls = KaleidoOnBehalfOfCalls.Exchange })
    .AddProcessHttpClient()
    .AddQueryableHttpClient()
    .AddMcp();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapKaleidoMcp("/mcp").RequireAuthorization();
app.Run();
```

MCP initialize reports the host's `AddKaleido()` `ServiceName` and `ServiceVersion`; the
Registry records its deployed `BuildVersion` separately ([ADR 0051](docs/decisions/0051-mcp-uses-service-identity.md)).
The participant hydrates the Registry's **full** metadata for binding and name resolution;
`tools/list` uses the Registry's **caller-filtered** view, and a Process result supplies the
current required/available step names. The client factories, not MCP, resolve versioned routes.
`AddMcp()` requires `Exchange`: the agent's user's token cannot be passed unchanged to another
service. Supply `TokenExchangeHandler` using the host's identity provider
([which token a service sends](docs/guide/callers-and-correlation.md#which-token-a-service-sends),
#574); a caller without an authenticated identity receives no tools. Configure the gateway's
per-version destinations in the same deployment as each service.

See the [shared HTTP client pipeline](src/Transports/Http/Kaleido.Http.Client/README.md), [Registry HTTP participant](src/Capabilities/Registry/Kaleido.Registry.Http.Client/README.md) and [MCP adapter](src/Mcp/Mcp/README.md) guides for configuration details, and the [consumer guide](docs/guide/README.md) for a complete service built step by step.

### Choose process storage

Every store a service uses is chosen explicitly: Process state, Process.Server idempotency admission and Eventing outbox have **no implicit in-memory defaults** ([ADR 0048](docs/decisions/0048-explicit-provider-registration-without-default-stores.md)). [`Kaleido.Provider.InMemory`](src/Providers/Kaleido.Provider.InMemory/README.md)'s `AddInMemoryProviders()` is a deliberate local/test choice; none of its records survives a restart or is shared between instances. Two different providers for one store conflict in either registration order ([ADR 0049](docs/decisions/0049-one-provider-per-store.md)). For local persistence, configure `ConnectionStrings:orders` (for example, `Data Source=kaleido-process.db`) and **replace** `.AddInMemoryProviders()` in the registration chain with `.AddSqliteProviders("orders")` before `builder.Build()`. Do not register both providers for the same stores.

[`Kaleido.Provider.SQLite`](src/Providers/Kaleido.Provider.SQLite/README.md) now implements the neutral Process/Process.Server/Eventing stores and Registry.Server's authority store (#623), but is a **single-machine reference implementation for samples and local development**, not the production-provider recommendation. Registration does not create the database: the host creates the schema once at startup (`SqliteKaleidoContextDbContext.Database.EnsureCreatedAsync()`, shown in the [provider README](src/Providers/Kaleido.Provider.SQLite/README.md#registration)). `EnsureCreated` never migrates an existing database; do not silently treat old HTTP-shaped replay rows as current opaque replays. The SQLite Registry authority store persists the typed Registry V1 `RegistryDocument` (contract, snapshot, diagnostics, services and routing) as JSON in each build's existing registration row. Old preview capability JSON, or a row with a missing or incorrect V1 contract descriptor, fails closed with `sqlite_invalid_stored_record` when read; the provider neither migrates nor deletes or resets that row. Plan an explicit data migration or recreate only disposable local data.

Production deployments provide and validate stores suited to their infrastructure: `IProcessContextStore` (process state), `IKaleidoOutboxStore` (every event until the relay publishes it), `IProcessTransactions` (state and outbox writes joined in one provider transaction) and Process.Server's `IProcessIdempotencyStore` (neutral admission/replay). Every record is scoped by the service and its version, so services may share one database, and one host per outbox database runs the relay (`AddOutboxRelay<TPublisher>()`) - see [ADR 0036](docs/decisions/0036-stores-scoped-by-service-and-a-shared-outbox-relay.md).

## The capability model

### Queryable: what information does the business know?

A source publishes business data; its query context describes search, filter, and sort capabilities. Views provide supported projections and parameters. Metadata describes fields, types, constraints, and paging. Queries read information; steps perform actions.

### Process: what can the business do?

Steps declare inputs and relationships; handlers implement behavior. The process has its own identity and current state. An authorized consumer reads that state to continue work rather than treating the conversation transcript as the process record.

### Discovery: how does a consumer find it?

Every HTTP service publishes its own caller-filtered local `GET /registry`, describing its Process/Queryable capabilities and callable relative paths. A backend that knows `(ServiceName, ServiceVersion, BaseUrl origin)` reads that target's local Registry with service credentials, validates the target and uses the published paths under the actual caller's identity; it need not discover other services or run a central authority. A local registry remains present even when central participation is enabled.

Only when explicitly opted in with `AddRegistryHttpParticipation()` does a service register with or read from a separate central Registry over the configured gateway with its credentials. The optional current MCP reader uses that central caller-visible view for tools. Discovery never replaces execution-time validation or authorization; neither a browser UI nor a YARP gateway host is supplied by Kaleido.

The Registry wire contracts are open so independent registries and routers can be built against them. Such infrastructure is operated, secured and supported by its own provider, not by a Kaleido-managed service; see [support](.github/SUPPORT.md) and the [Apache 2.0 license](LICENSE) for the existing OSS terms.

## Deployment responsibilities

The application and host retain business authority: authentication, authorization, downstream credentials, record-level access, domain validation, and required approvals. A `processId` identifies work; it is not proof of permission. Tool descriptions, prompts, lookups, and confirmation hints guide interaction; they do not enforce permission or prove human consent.

Validate production storage, recovery, privacy, and retry behavior for the deployment. Running several instances is covered in the guide's [deployment page](docs/guide/deployment.md#several-instances). Business side effects and framework-state persistence are not automatically one transaction; Kaleido does not promise exactly-once execution of arbitrary external effects.

## Packages

| Package | Purpose |
| --- | --- |
| [`Kaleido`](src/Core/Kaleido) | Foundation: identity, metadata, correlation and builder |
| [`Kaleido.Contracts`](src/Core/Kaleido.Contracts) | Dependency-free public Registry V1 data definitions shared by local and central publishers |
| [`Kaleido.Eventing`](src/Events/Kaleido.Eventing) | Generic event writer, redaction, outbox store and relay |
| [`Kaleido.Process`](src/Capabilities/Process/Kaleido.Process) / [`Kaleido.Process.Http`](src/Capabilities/Process/Kaleido.Process.Http) | Local Process runtime/Registry projection; service-local HTTP wire/bindings |
| [`Kaleido.Process.Grpc`](src/Capabilities/Process/Kaleido.Process.Grpc) / [`Server`](src/Capabilities/Process/Kaleido.Process.Grpc.Server) / [`Client`](src/Capabilities/Process/Kaleido.Process.Grpc.Client) | Capability-owned typed protobuf, gRPC execute/state RPCs, pinned outbound calls and distinct idempotency replay |
| [`Kaleido.Queryable`](src/Capabilities/Queryable/Kaleido.Queryable) | Query source/view registration and execution |
| [`Kaleido.Queryable.Client`](src/Capabilities/Queryable/Kaleido.Queryable.Client) | Neutral outbound source/view client and service-version factory contracts |
| [`Kaleido.Queryable.Http`](src/Capabilities/Queryable/Kaleido.Queryable.Http) | HTTP query request bodies, CLR-to-wire conversion and service-local query routes |
| [`Kaleido.Queryable.Http.Client`](src/Capabilities/Queryable/Kaleido.Queryable.Http.Client) | Outbound source/view queries using published Registry HTTP bindings |
| [`Kaleido.Queryable.Http.Server`](src/Capabilities/Queryable/Kaleido.Queryable.Http.Server) | ASP.NET source/view query endpoints over the local Queryable catalog |
| [`Kaleido.Queryable.Grpc`](src/Capabilities/Queryable/Kaleido.Queryable.Grpc) / [`Server`](src/Capabilities/Queryable/Kaleido.Queryable.Grpc.Server) / [`Client`](src/Capabilities/Queryable/Kaleido.Queryable.Grpc.Client) | Capability-owned protobuf and source/view RPCs over the neutral Queryable runtime |
| [`Kaleido.Server`](src/Transports/Kaleido.Server) | Transport-neutral authorization mode and service defaults |
| [`Kaleido.Http`](src/Transports/Http/Kaleido.Http) | Shared HTTP JSON, headers and errors; optional external router-prefix helper |
| [`Kaleido.Http.Server`](src/Transports/Http/Kaleido.Http.Server) | Generic ASP.NET filters and caller handling |
| [`Kaleido.Http.Client`](src/Transports/Http/Kaleido.Http.Client) | Shared outbound HTTP pipeline and caller-credential guard |
| [`Kaleido.Grpc`](src/Transports/Grpc/Kaleido.Grpc) / [`Client`](src/Transports/Grpc/Kaleido.Grpc.Client) / [`Server`](src/Transports/Grpc/Kaleido.Grpc.Server) | Shared bounded correlation, caller credential/channel/resilience boundary and ASP.NET gRPC authorization |
| [`Kaleido.Hosting`](src/Composed/Hosts/Kaleido.Hosting) / [`Kaleido.Hosting.Http`](src/Composed/Hosts/Kaleido.Hosting.Http) / [`Kaleido.Hosting.Grpc`](src/Composed/Hosts/Kaleido.Hosting.Grpc) | Neutral `AddCapabilities()` and explicit service-local HTTP/gRPC host composition |
| [`Kaleido.Clients`](src/Composed/Libraries/Kaleido.Clients) / [`Kaleido.Clients.Http`](src/Composed/Libraries/Kaleido.Clients.Http) / [`Kaleido.Clients.Grpc`](src/Composed/Libraries/Kaleido.Clients.Grpc) | Neutral outbound contracts and separate HTTP/gRPC client bundles, with direct targets by default or explicit central participation |
| [`Kaleido.Registry`](src/Capabilities/Registry/Kaleido.Registry) | Core-only Registry descriptions, bindings and read contracts |
| [`Kaleido.Registry.Server`](src/Capabilities/Registry/Kaleido.Registry.Server) / [`Kaleido.Registry.Client`](src/Capabilities/Registry/Kaleido.Registry.Client) | Current central authority implementation (to be separated under #642) and the OSS opt-in participant client |
| [`Kaleido.Registry.Http`](src/Capabilities/Registry/Kaleido.Registry.Http) / [`Server`](src/Capabilities/Registry/Kaleido.Registry.Http.Server) / [`Client`](src/Capabilities/Registry/Kaleido.Registry.Http.Client) | Fixed HTTP URLs, listener and participant adapter |
| [`Kaleido.Registry.Grpc`](src/Capabilities/Registry/Kaleido.Registry.Grpc) / [`local`](src/Capabilities/Registry/Kaleido.Registry.Grpc.Server) / [`control`](src/Capabilities/Registry/Kaleido.Registry.Control.Grpc.Server) / [`client`](src/Capabilities/Registry/Kaleido.Registry.Grpc.Client) | Typed V1 protobuf, app-reader-only and caller-filtered local discovery, central authority and explicit direct/central clients |
| [`Kaleido.Mcp`](src/Mcp/Mcp) | Caller-visible registry-derived MCP tools and guided continuation |
| [`Kaleido.Provider`](src/Providers/Kaleido.Provider) | Dependency bundle for Process, Process.Server and Eventing store contracts (no provider selection) |
| [`Kaleido.Provider.InMemory`](src/Providers/Kaleido.Provider.InMemory) | Explicit singleton in-memory state, admission and outbox implementations for tests/development |
| [`Kaleido.Provider.SQLite`](src/Providers/Kaleido.Provider.SQLite) | One reference SQLite implementation of Process state/transactions, neutral admission, Eventing outbox and Registry authority stores |
| [`Kaleido.Observability.OpenTelemetry`](src/Observability/Observability.OpenTelemetry) | Opt-in telemetry export |
| [`Kaleido.Analyzers`](tools/analyzers/Kaleido.Analyzers) | Consumer compile-time checks (`KAL2xxx`), included by `Kaleido` |

HTTP and gRPC packages are independent, with transport-neutral capability contracts. The `Kaleido.Grpc` family provides real protobuf RPCs and independent Python interoperability over a TLS/ALPN dual host; it does not supply a managed router or require one for direct targets.

### Prerequisites

- **Running direct services:** no central Registry, gateway, router or shared account is required. A caller can use one service's origin and local Registry; a multi-service API backend owns explicit versioned target origins and caller/service credentials. The optional central/MCP recipe has its own gateway and authentication requirements below.
- **Using the packages:** they target `net10.0` only, so a service must run on .NET 10 or later ([support window](docs/VERSIONING.md#support-window), [ADR 0055](docs/decisions/0055-net10-only-runtime-target.md)). `Kaleido.Http.Server`, `Kaleido.Registry.Http` and `Kaleido.Mcp` need ASP.NET Core (`Microsoft.AspNetCore.App`). An existing .NET 8/9 host must retarget and deploy a supported runtime before updating Kaleido; upgrade the exact-version Kaleido package set together and review ASP.NET Core/EF Core behavior. Trimmed and NativeAOT publishing are not supported ([deployment modes](docs/VERSIONING.md#deployment-modes)).
- **Building this repository:** the .NET 10 SDK and C# 14, pinned in `global.json` and `Directory.Build.props`. Visual Studio users need Visual Studio 2026 with .NET 10 support; the `dotnet` CLI does not require Visual Studio.

### Install

The packages are previews. Tagged versions are published to **nuget.org**, so no extra source is needed ([releasing](docs/RELEASING.md)). For a direct HTTP Process/Queryable service, start with the composed host and **explicitly** choose a store (in-memory is for local evaluation only):

```bash
dotnet add package Kaleido.Hosting.Http --prerelease
dotnet add package Kaleido.Provider.InMemory --prerelease  # local evaluation only
```

The host brings its required foundation, capability and HTTP dependencies transitively. For a purpose-built backend making direct calls to known target origins, add the HTTP clients; it does not need a central Registry host or `AddRegistryHttpParticipation()`:

```bash
dotnet add package Kaleido.Clients.Http --prerelease
```

Add optional integrations only for the roles you actually deploy:

```bash
dotnet add package Kaleido.Provider.SQLite --prerelease             # local reference stores
dotnet add package Kaleido.Observability.OpenTelemetry --prerelease  # opt-in telemetry export
dotnet add package Kaleido.Registry.Http.Client --prerelease         # explicit central Registry participation
dotnet add package Kaleido.Registry.Http.Server --prerelease         # optional central authority host
dotnet add package Kaleido.Mcp --prerelease                          # optional current preview MCP reader
```

Individual `Kaleido.Process`, `Kaleido.Queryable`, `Kaleido.Eventing` and their HTTP Server/Client packages can also be referenced for owner-level composition; they are not additional central prerequisites. The optional central client/authority and MCP packages remain in this OSS repository.

HTTP adapters bring their required `Kaleido.Http`, `Kaleido.Server`, capability-neutral clients, portable Registry contracts and core dependencies transitively. The packages move together: upgrade all Kaleido packages a project references at once ([versioning](docs/VERSIONING.md#versions)).

Preview builds between tags are published only to the repository's GitHub Packages feed, `https://nuget.pkg.github.com/no1ross/index.json`; to use one, add that feed as a source with a GitHub token that can read packages:

```bash
dotnet nuget add source https://nuget.pkg.github.com/no1ross/index.json --name kaleido --username <github-user> --password <token-with-read:packages>
```

## Documentation

- **[Consumer guide](docs/guide/README.md)**: how Kaleido works end to end and how to choose its options, with compiled, tested examples. Start here.
- [Architecture map](docs/architecture/README.md) — canonical architecture by behavioral owner
- [Process authoring: steps, handlers, lookups](docs/architecture/capabilities/process-authoring.md) and [Queryable authoring: sources and views](docs/architecture/capabilities/queryable-authoring.md)
- [Core runtime](src/Core/Kaleido/README.md)
- [HTTP transport](src/Transports/Http/Kaleido.Http.Server/README.md) and [shared HTTP contracts](src/Transports/Http/Kaleido.Http/README.md)
- [Shared HTTP client pipeline](src/Transports/Http/Kaleido.Http.Client/README.md) and [Registry HTTP client](src/Capabilities/Registry/Kaleido.Registry.Http.Client/README.md)
- [MCP adapter](src/Mcp/Mcp/README.md)
- [Information requests](docs/architecture/capabilities/information-requests.md)
- [Authorization](docs/architecture/authorization.md)
- [Error codes](docs/ERROR_CODES.md)
- [Correlation](docs/architecture/correlation.md)
- [Analyzers (KAL rules)](docs/ANALYZERS.md)
- [Versioning, compatibility and support](docs/VERSIONING.md)
- [Decision records](docs/decisions/README.md), starting with [process engine, not decision maker](docs/decisions/0001-process-engine-not-decision-maker.md)
- [SQLite reference provider](src/Providers/Kaleido.Provider.SQLite/README.md)
- [OpenTelemetry provider](src/Observability/Observability.OpenTelemetry/README.md)
- [Prior authorization sample](https://github.com/no1ross/Kaleido-Samples-PriorAuth) and [e-commerce sample](https://github.com/no1ross/Kaleido-Samples-ECommerce), each in its own repository

## Project status

Kaleido is being prepared for its first public release. The current focus is refining the public API, strengthening and validating execution and authorization behavior, validating package composition, and keeping documentation aligned with the implementation.

The MCP adapter is implemented, not merely a planned AI integration. That does not make the preview a production-readiness certification. Use preview releases for evaluation and experimentation; what holds during the preview, and what 1.0 decides, is in [Versioning, compatibility and support](docs/VERSIONING.md).

## Contributing

Issues, design feedback, and focused pull requests are welcome: see [CONTRIBUTING.md](.github/CONTRIBUTING.md) (setup, the per-commit gate, pull requests) and [SUPPORT.md](.github/SUPPORT.md) for questions. Start with [AGENTS.md](AGENTS.md) and the [architecture map](docs/architecture/README.md) before making structural changes. Everyone follows the [code of conduct](.github/CODE_OF_CONDUCT.md).

## Security

Report vulnerabilities privately, never in a public issue: see [SECURITY.md](.github/SECURITY.md).

## License

Kaleido is licensed under the [Apache License 2.0](LICENSE).

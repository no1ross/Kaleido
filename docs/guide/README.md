# Kaleido consumer guide

How Kaleido works end to end, and how to choose between its options. This guide is organized by
concept; it links to the [architecture map](../architecture/README.md), project READMEs and decision records
(`docs/decisions`) for the details, instead of repeating them.

> **Support status: preview.** Kaleido is pre-1.0. Public APIs and wire contracts can still change
> between previews; breaking changes are listed in the [CHANGELOG](../../CHANGELOG.md). See
> [VERSIONING](../VERSIONING.md).

## What Kaleido is

A framework for **business services that tell their callers what to do next**. A service publishes
what it knows (**queries**) and what it can do (**process steps**). Every step's answer says what is
required or available next, so a UI, another service or an AI agent can follow the process without
hard-coding it. Kaleido is a process engine, never a business decision maker
([ADR 0001](../decisions/0001-process-engine-not-decision-maker.md)): your handlers decide; Kaleido
applies the rules you declared and records what happened.

```mermaid
flowchart LR
    caller["UI / service / purpose-built API backend"]
    targets["Explicit service name + version + BaseUrl origin per target"]
    orders["Orders service<br/>GET /registry, /processes/..., /queryable/..."]
    other["Other service<br/>GET /registry, /processes/..., /queryable/..."]
    orderStore[("Orders stores")]
    otherStore[("Other service stores")]

    caller --> targets
    targets -- "service-credential local read; actual-caller execution" --> orders
    targets -- "service-credential local read; actual-caller execution" --> other
    orders --> orderStore
    other --> otherStore
```

Each service maps and retains its own local Registry alongside its capability endpoints, with no central Registry, router, gateway or account required. The backend owns its explicit target list and follows each target's published relative bindings; pin Process versions and hand-offs. `AddClients()` defaults to direct targets. No generic browser UI is shipped. Central participation is **optional**: `Kaleido:Client:BaseUrl` selects registration/hydration with either an externally managed router or the optional combined Registry/YARP host; direct Targets remain independent. The current preview MCP reader is an optional central-discovery consumer, not the default diagram above. See [Getting started](getting-started.md) and [Deployment](deployment.md).

## Reading order

| Page | What you learn |
| --- | --- |
| [Getting started](getting-started.md) | A service from zero: a query source, two steps, HTTP, then MCP |
| [HTTP consumers](consumers.md) | Caller-filtered Registry, process run loop, forms, idempotency, errors and hand-offs (PriorAuth UI example) |
| [Configuration reference](../CONFIGURATION.md) | Every bindable key, owner, default, validation and precedence |
| [Settings example](examples/kaleido-settings.jsonc) | Annotated superset of all owners (not a single deployable host) |
| [Host profiles](#configuration-and-host-profiles) | Strict JSON examples for direct, central, authority, router, MCP and local development |
| [Processes](processes.md) | Steps, handlers, relationships, outcomes, changing a step |
| [Queries](queries.md) | Sources, views, query contexts, paging and counting, delegated sources |
| [Information requests](information-requests.md) | Questions decided at runtime, conditional questions |
| [Callers and correlation](callers-and-correlation.md) | Complete host-owned policy inventory and IdP claim-mapping examples, the tokens calls carry, request and process ids across services |
| [Events and the outbox](events-and-outbox.md) | Which events exist, when they are written, the delivery guarantees |
| [Persistence](persistence.md) | Store contracts, explicit provider choices, SQLite, your own store, atomicity |
| [Deployment](deployment.md) | Several instances, schemas, health, what to monitor |
| [Choosing options](choosing-options.md) | Decision tables for every `Add*` registration |

## Configuration and host profiles

The [complete key reference](../CONFIGURATION.md) and [commented JSONC superset](examples/kaleido-settings.jsonc) describe the same owner-scoped layout. Pick a deployable strict JSON profile: [direct service](examples/direct-service.json), [central participant](examples/central-participant.json), [dedicated authority](examples/authority.json), [combined authority/router](examples/combined-router.json), [MCP reader](examples/mcp-reader.json), or [local development](examples/local-development.json). Profiles contain no real credentials; host code still registers stores, handlers, listeners and policies. Direct targets and central BaseUrl must not coexist; `None` authority authorization is Development-only.

Every C# example is one **orders** service that grows page by page. It is compiled
(`docs/guide/examples`, under Kaleido's consumer analyzers), each block on a page is checked against
it in CI (`tools/docs/check-guide-snippets.py`), and its scenarios run in the matching
[Hosting HTTP](../../tests/Composed/Hosts/Kaleido.Hosting.AspNet.FunctionalTests/Kaleido.Hosting.AspNet.FunctionalTests.csproj),
[SQLite](../../tests/Providers/Kaleido.Provider.SQLite.FunctionalTests/Kaleido.Provider.SQLite.FunctionalTests.csproj),
[MCP](../../tests/Mcp/Mcp.FunctionalTests/Kaleido.Mcp.FunctionalTests.csproj) and
[Queryable](../../tests/Capabilities/Queryable/Kaleido.Queryable.FunctionalTests/Kaleido.Queryable.FunctionalTests.csproj)
functional suites.

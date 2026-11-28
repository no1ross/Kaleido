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
    caller["UI / service / AI agent"]
    mcp["Kaleido.Mcp<br/>(caller-visible tools)"]
    client["Kaleido.Clients.Http<br/>(published bindings from known local version or central view)"]
    gateway["Gateway<br/>/{service}/{version}"]
    registry["Kaleido.Registry.Server + Registry.Http.Server<br/>(optional central discovery)"]
    http["Process/Queryable.Http.Server<br/>(versioned endpoints and local registry)"]
    core["Kaleido foundation + hosted Process / Queryable / Eventing"]
    store[("your stores<br/>(state, outbox, idempotency)")]

    caller -- "MCP tools" --> mcp
    caller -- "HTTP" --> gateway
    mcp --> client --> gateway
    gateway --> http --> core --> store
    http -- "register + heartbeat" --> registry
    client -- "hydrate when opted in" --> registry
```

Without central participation, an outbound client instead reads only the known target's
`/{service}/{version}/registry` through the gateway. It never guesses a current version or
switches discovery modes during an outage ([ADR 0053](../decisions/0053-versioned-local-registry-and-optional-central-participation.md)). The MCP reader shown above still uses central discovery for an agent's full tool list.

## Reading order

| Page | What you learn |
| --- | --- |
| [Getting started](getting-started.md) | A service from zero: a query source, two steps, HTTP, then MCP |
| [Settings example](examples/kaleido-settings.jsonc) | Complete Core and Queryable JSON settings, with code-only inputs noted; add other owners as their projects are processed |
| [Processes](processes.md) | Steps, handlers, relationships, outcomes, changing a step |
| [Queries](queries.md) | Sources, views, query contexts, paging and counting, delegated sources |
| [Information requests](information-requests.md) | Questions decided at runtime, conditional questions |
| [Callers and correlation](callers-and-correlation.md) | Authorization, the tokens calls carry, request and process ids across services |
| [Events and the outbox](events-and-outbox.md) | Which events exist, when they are written, the delivery guarantees |
| [Persistence](persistence.md) | Store contracts, explicit provider choices, SQLite, your own store, atomicity |
| [Deployment](deployment.md) | Several instances, schemas, health, what to monitor |
| [Choosing options](choosing-options.md) | Decision tables for every `Add*` registration |

Every C# example is one **orders** service that grows page by page. It is compiled
(`docs/guide/examples`, under Kaleido's consumer analyzers), each block on a page is checked against
it in CI (`tools/docs/check-guide-snippets.py`), and its scenarios run in the matching
[Hosting HTTP](../../tests/Composed/Hosts/Kaleido.Hosting.Http.FunctionalTests/Kaleido.Hosting.Http.FunctionalTests.csproj),
[SQLite](../../tests/Providers/Kaleido.Provider.SQLite.FunctionalTests/Kaleido.Provider.SQLite.FunctionalTests.csproj),
[MCP](../../tests/Mcp/Mcp.FunctionalTests/Kaleido.Mcp.FunctionalTests.csproj) and
[Queryable](../../tests/Capabilities/Queryable/Kaleido.Queryable.FunctionalTests/Kaleido.Queryable.FunctionalTests.csproj)
functional suites.

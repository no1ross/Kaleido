# Getting started

A small **orders** service from zero: a query source (what the service knows), two process steps
(what it can do), published over HTTP, then to AI agents over MCP. The code is the guide's compiled
example (`docs/guide/examples/GettingStarted`); a test runs it as shown here.

## 1. The data

In a real service this is your database; here, a list in memory:

<!-- snippet: getting-started-store -->
```csharp
// The orders themselves: in a real service, your database.
public sealed class OrderBook
{
    private readonly ConcurrentDictionary<int, OrderQueryContext> _orders = new();
    private int _lastNumber;

    public IEnumerable<OrderQueryContext> All => _orders.Values;

    public int Place(string item, int quantity)
    {
        var number = Interlocked.Increment(ref _lastNumber);
        _orders[number] = new OrderQueryContext { Number = number, Item = item, Quantity = quantity };
        return number;
    }
}
```

## 2. A query source

A **query context** describes what callers may ask: which fields they can filter, search and sort
by. The **source** returns an `IQueryable` of it; Kaleido applies the caller's filters, search, sort
and paging. Descriptions appear in the service's local registry, which UIs can read (KAL2015).

<!-- snippet: getting-started-source -->
```csharp
// What can be asked about orders: the query context declares what is filterable, searchable and
// sortable; the source says where the data comes from.
public sealed record OrderQueryContext : IQueryContext
{
    [Description("The order number.")]
    [Filterable(FilterOperator.Equals)]
    [Sortable]
    public int Number { get; init; }

    [Description("What was ordered.")]
    [Searchable(Priority = 1, MatchMode = MatchMode.Contains)]
    public string Item { get; init; } = string.Empty;

    [Description("How many were ordered.")]
    public int Quantity { get; init; }
}

[QuerySource(
    DisplayName = "Orders",
    Description = "The orders placed in the shop.",
    DefaultSortField = nameof(OrderQueryContext.Number))]
[Pageable(DefaultSize = 20, MaxSize = 100)]
public sealed class OrderSource(OrderBook orders) : IQuerySource<OrderQueryContext>
{
    public IQueryable<OrderQueryContext> CreateQuery(QueryExecutionContext executionContext) =>
        orders.All.AsQueryable();
}
```

## 3. Two process steps

A **step** is a business action: a record of its inputs (projected once from supported annotations into Registry V1 rules and validated against those rules at runtime) and a **handler** that does the work. The handler's result says what comes next: here, placing an order
requires the confirmation. `[DependsOn<PlaceOrderStep>]` makes confirming impossible before an order
exists. See [Processes](processes.md).

<!-- snippet: getting-started-steps -->
```csharp
// What can be done: placing an order starts a process; confirming it is the next step.
[ProcessStep(
    DisplayName = "Place order",
    Description = "Places an order for an item.")]
public sealed record PlaceOrderStep : IProcessStep
{
    [Required]
    [Description("What to order.")]
    [InputItem(InputItemType.Text)]
    public required string Item { get; init; }

    [Range(1, 10)]
    [Description("How many to order, from 1 to 10.")]
    public int Quantity { get; init; } = 1;
}

public sealed record PlacedOrder
{
    [Description("The number of the order placed.")]
    public int Number { get; init; }
}

public sealed class PlaceOrderHandler(OrderBook orders) : IProcessStepHandler<PlaceOrderStep, PlacedOrder>
{
    public Task<ProcessStepHandlerResult<PlacedOrder>> ExecuteAsync(
        PlaceOrderStep processStep,
        ProcessStepContext context,
        CancellationToken cancellationToken) =>
        Task.FromResult(
            ProcessStepHandlerResult
                .Success(new PlacedOrder { Number = orders.Place(processStep.Item, processStep.Quantity) })
                .Next<ConfirmOrderStep>());
}

[ProcessStep(
    DisplayName = "Confirm order",
    Description = "Confirms the order placed in this process.",
    RequiresConfirmation = true)]
[DependsOn<PlaceOrderStep>]
public sealed record ConfirmOrderStep : IProcessStep;

public sealed class ConfirmOrderHandler : IProcessStepHandler<ConfirmOrderStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(
        ConfirmOrderStep processStep,
        ProcessStepContext context,
        CancellationToken cancellationToken) =>
        Task.FromResult(ProcessStepHandlerResult.Success());
}
```

## 4. Publish it over HTTP

Run the orders service directly: no gateway, central Registry host or `Kaleido:Client:BaseUrl` setting
is needed. Register Kaleido with the assemblies to scan, then map its endpoints. Kaleido finds
the source, steps and handlers and checks them at startup (a step without a handler, a broken
relationship or missing metadata fails before the first request). The service's local `GET /registry`
describes only its own `orders` version `1` capabilities and their HTTP bindings.

<!-- snippet: getting-started-host -->
```csharp
services.AddSingleton<OrderBook>();

var orders = services.AddKaleido(configuration, new()
{
    ServiceName = "orders",
    ServiceVersion = "1",
    Assemblies = [typeof(OrderSource).Assembly],
})
    .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } }) // local evaluation only
    .AddInMemoryProviders();  // local evaluation only: nothing survives a restart
```

`AddKaleido()` installs only the foundation. `AddHosting()` composes Server authorization, discovered Process/Queryable capabilities, Eventing, their HTTP adapters and the service's own caller-filtered `GET /registry`; it neither chooses a store nor starts central Registry participation. `AddInMemoryProviders()` explicitly chooses process state, idempotency records and an event outbox that live in this process and are lost on restart. Without a choice the host does not start (`stores_not_chosen`): a service
never keeps them in memory by accident. A deployed service registers durable stores instead
([Persistence](persistence.md), [ADR 0028](../decisions/0028-stores-are-chosen-explicitly.md)).

<!-- snippet: getting-started-map -->
```csharp
endpoints.MapKaleido();
```

`MapKaleido()` maps the installed local capability endpoints and the local Registry read on this host. The first service does not register with a central authority or install outbound clients. If it later makes local-only outbound calls, it must name the target service and version. The separate MCP recipe below opts the same Orders service into central publication and outbound HTTP clients explicitly. See the [HTTP hosting README](../../src/Composed/Hosts/Kaleido.Hosting.AspNet/README.md) for these separate host roles.

> `AuthorizationMode.None` leaves every capability open and maps only in Development for local evaluation.
> The default is `Authenticated`; see [Callers and correlation](callers-and-correlation.md).

## 5. Call it

```mermaid
sequenceDiagram
    autonumber
    participant C as Caller
    participant S as orders service (version 1)

    C->>S: GET /registry
    S-->>C: orders v1 steps, sources and local HTTP bindings

    rect rgba(70, 130, 180, 0.25)
        Note over C,S: Start a process
        C->>S: POST /processes/steps/PlaceOrderStep { processStep: { item, quantity } }
        S-->>C: status completed, result { number }, processId, requiredStep ConfirmOrderStep
    end

    rect rgba(70, 130, 180, 0.25)
        Note over C,S: Continue it
        C->>S: POST /processes/steps/ConfirmOrderStep (X-Kaleido-Process-Id)
        S-->>C: status completed, nothing required next
    end

    C->>S: POST /queryable/OrderSource/query { query: { searchText: "Book" } }
    S-->>C: results, totalCount
```

- **Place an order:** `POST /processes/steps/PlaceOrderStep` with
  `{ "processStep": { "item": "Book", "quantity": 2 } }`. The answer carries the new `processId`, the
  handler's `result`, and `requiredStep`: the step to call next.
- **Continue the process:** `POST /processes/steps/ConfirmOrderStep`, with the process id in
  the `X-Kaleido-Process-Id` header.
- **Query the orders:** `POST /queryable/OrderSource/query` with
  `{ "query": { "searchText": "Book" } }`, or a `filter`, `sort` and `page`
  ([Queries](queries.md#the-query-a-caller-sends)).
- **Discover this service:** `GET /registry` on the orders host lists its steps, sources,
  local HTTP bindings, inputs and descriptions (filtered for the caller). It has no
  `/registry/availability` endpoint; that belongs to a separate central authority.

The routes, the body shapes and the error answers are in the
[`Kaleido.Process.Hosting` README](../../src/Capabilities/Process/Kaleido.Process.Hosting/README.md).

### Call a known second service without central discovery

A purpose-built Orders API that needs Customers configures that target's identity and trusted origin, not a central Registry or router. Neither service calls `AddControlRegistry()`; the Customers service still serves its own V1 `GET /registry` alongside its capability routes:

```json
{
  "Kaleido": {
    "Targets": [
      { "ServiceName": "customers", "ServiceVersion": "1", "BaseUrl": "https://customers-v1.internal/" }
    ]
  }
}
```

Register `AddClients()` on the consuming host after `AddKaleido(...)`, then request `IKaleidoQueryableClientFactory.GetClient("customers", "1")`. Before the host starts, the Registry client reads `https://customers-v1.internal/registry` with a service credential, requires the V1 `kaleido-registry/1.0` contract, checks that the single published `ServiceDefinition.Id` is exactly `customers` version `1`, verifies safe HTTP bindings and retains the validated catalog for the host's lifetime. The Queryable client uses only its published POST `BindingDefinition.Path` at that same trusted origin; a Process client similarly uses a named step's V1 binding and pins hand-offs to their target `ServiceVersion`. The Customers host must admit trusted app-only discovery through `Kaleido:Registry:LocalReaderPolicy`, and its Queryable endpoint still authorizes the actual caller. Configure the host's credential handler to supply an app token for discovery and forward or exchange the user's token for calls made for that user. Do not configure `Kaleido:Client:BaseUrl` or call `AddRegistryHttpParticipation()` for this direct mode. If the Customers catalog cannot be verified, the Orders host fails startup rather than guessing a route or falling back to another service. The [two-origin functional test](../../tests/Composed/Hosts/Kaleido.Hosting.AspNet.FunctionalTests/LocalOutboundHttpFunctionalTests.cs) exercises this flow without a central authority.

## 6. Publish it to AI agents (MCP)

The current MCP adapter requires central Registry discovery: this is a separate, explicit opt-in
recipe, not a prerequisite for the first Orders service. For this recipe, run a
[central registry host](../../src/Capabilities/Registry/Kaleido.Registry.Server/README.md#a-registry-host)
and configure the gateway URL as `Kaleido:Client:BaseUrl` on the publisher and reader. The gateway routes
`/registry` to the authority and the Orders service's published HTTP routes to the Orders host. It can be an externally managed router or the optional [combined Registry/YARP host](../../src/Capabilities/Registry/Kaleido.Registry.Router/README.md) with trusted service/version/VIP configuration; the publisher and reader use the same BaseUrl signal either way.
Call `OrdersService.AddOrdersWithCentralRegistry(services, configuration)` instead of `AddOrders()`
for the publisher; it reuses the same service configuration and adds
`AddClients()`; `AddHosting()` already selects participation from BaseUrl. Its `MapOrders()` still maps the local endpoints.
The reader-only MCP host presents the central Registry's caller-filtered tools and invokes published
Process/Queryable clients with exchanged user credentials; it can present several registered services
without registering local runtimes ([MCP README](../../src/Mcp/Mcp/README.md)).

<!-- snippet: getting-started-mcp -->
```csharp
services.AddAuthentication("Bearer").AddJwtBearer(options =>
{
    options.Authority = configuration["Authentication:Authority"];
    options.Audience = configuration["Authentication:Audience"];
});
services.AddAuthorization();

services.AddKaleido(configuration, new()
{
    ServiceName = "mcp-reader",
    ServiceVersion = "1",
    Assemblies = [typeof(OrderSource).Assembly],
    TypeFilter = _ => false,
})
    .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
    .AddHttp()
    .AddKaleidoClientHandler<TokenExchangeHandler>()
    .AddClients(new() { OnBehalfOfCalls = KaleidoOnBehalfOfCalls.Exchange })
    .AddMcp();
```

`AddMcp()` requires generic HTTP, BaseUrl-selected Registry hydration and both capability clients; it also
refuses to start unless `Kaleido:Client:OnBehalfOfCalls` is `Exchange`
(`mcp_on_behalf_of_calls_not_exchanged`). Authenticate the MCP endpoint with the host's JWT scheme
and provide a handler that exchanges the user's token, not one that forwards it unchanged. Anonymous
callers receive no tools and cannot trigger a service-credential Registry read
([Which token a service sends](callers-and-correlation.md#which-token-a-service-sends)). Configure `Authentication:Authority` and `Authentication:Audience` for the trusted JWT issuer and register the host's `ITokenExchange` implementation before starting this host.

<!-- snippet: getting-started-mcp-map -->
```csharp
app.UseAuthentication();
app.UseAuthorization();
app.MapKaleidoMcp("/mcp").RequireAuthorization();
```

An MCP-only reader does not map Process or Queryable endpoints. MCP initialize reports the same
`ServiceName`/`ServiceVersion` set by `AddKaleido()`; the Registry tracks a deployed `BuildVersion`
separately ([ADR 0051](../decisions/0051-mcp-uses-service-identity.md)). It hydrates one full participant
Registry for metadata and version-pinned client routing; ordinary `tools/list` still reads the
caller's filtered Registry view, and a Process result supplies the current step names. The
gateway routes central `/registry` to the authority and published `/processes` and `/queryable`
paths to the Orders host:

```json
{ "Kaleido": { "BaseUrl": "https://gateway.internal/", "OnBehalfOfCalls": "Exchange" } }
```

An agent connected to `/mcp` sees one tool per capability, named `orders_<capability>` (the
service name, then the source or step; [naming](../../src/Mcp/Mcp/README.md#tools)). After
"Place order" it is told that "Confirm order" is next, and that it should ask the user to
confirm (`RequiresConfirmation`). See the [MCP adapter README](../../src/Mcp/Mcp/README.md).

## Next

- [Processes](processes.md): relationships, outcomes and what the caller is told.
- [Persistence](persistence.md): choose stores explicitly; the in-memory providers in this example are for evaluation, not production.

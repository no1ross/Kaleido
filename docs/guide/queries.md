# Queries

What a service **knows**. A query never changes anything; steps do ([Processes](processes.md)). The
examples continue the orders service (`docs/guide/examples/Queries`); a test runs each of them.

## Sources, query contexts and views

| Piece | What it is |
|---|---|
| **Query context** (`IQueryContext`) | The record callers query: its attributes declare what is filterable (with which operators), searchable and sortable, and describe each field |
| **Source** (`IQuerySource<TContext>`, or `IQuerySourceAsync<TContext>`) | Returns an `IQueryable` of the query context: an EF Core query, a list in memory, anything LINQ can run |
| **View** (`IQueryViewSource<TSource, TContext, TView>`, optionally with parameters) | A projection of a local source for one purpose (a list, a card), with its own paging |
| **Delegated source** (`IDelegatedQuerySource<TContext, TResult>`, optionally with parameters) | Answers the query itself, for data Kaleido cannot run as LINQ (another service's API, a search engine) |

The source of the [getting-started](getting-started.md#2-a-query-source) example is a local source;
every attribute and rule is in [Queryable authoring](../architecture/capabilities/queryable-authoring.md).

```mermaid
flowchart LR
    request["Caller's query<br/>(searchText, filter, sort, page, parameters)"]
    validate["Validate against the<br/>query context's attributes"]
    source["Source<br/>IQueryable of the context"]
    view["View<br/>(optional projection)"]
    exec["Executor<br/>list the page; count when the page is full"]
    result["results + totalCount"]

    request --> validate --> source --> view --> exec --> result
```

## The query a caller sends

`POST /queryable/{Source}/query`, or `/queryable/{Source}/{View}/query` on the service's own origin (name/version identify the target but are not local URL prefixes):

```json
{
  "parameters": { "minimumQuantity": 5 },
  "query": {
    "searchText": "Book",
    "filter": { "condition": { "field": "Number", "operator": "Equals", "values": [2] } },
    "sort": [{ "field": "Number", "direction": "Descending" }],
    "page": { "size": 10, "offset": 0 }
  }
}
```

- Kaleido **validates** the query against the declared capabilities: a field that is not
  `[Filterable]` with that operator, or not `[Sortable]`, is a **400**, never silently ignored.
- It **applies** search, filters, sort and paging to the source's `IQueryable`, so on EF Core they
  reach the database.
- It **pages** with `[Pageable(DefaultSize, MaxSize)]` (both required, greater than zero, the default
  no greater than the maximum); without a sort, results are ordered by the `DefaultSortField`, so pages
  are stable.
- It **counts** the total only when the page cannot tell (a full page, or an empty page past the
  start); `totalCount` is always the number of matching results.

The query wire contract and endpoint behavior: [`Kaleido.Queryable.Hosting` README](../../src/Capabilities/Queryable/Kaleido.Queryable.Hosting/README.md). Source and view relative paths are published by the service's local `/registry`; an explicitly participating central Registry can also distribute the bindings. .NET clients validate and use those published paths at the configured target origin (or via the central gateway with service/version routing headers), rather than constructing paths ([ADR 0056](../decisions/0056-service-local-registry-and-direct-targets.md)).

## Views

<!-- snippet: queries-view -->
```csharp
// A view: one projection of a source, for one purpose (here, a list), with its own paging.
public sealed record OrderLine
{
    [Description("The order number and what was ordered.")]
    public string Label { get; init; } = string.Empty;
}

[QueryView(
    DisplayName = "Order lines",
    Description = "One line per order, for lists.",
    DefaultSortField = nameof(OrderQueryContext.Number))]
[Pageable(DefaultSize = 10, MaxSize = 50)]
public sealed class OrderLineView : IQueryViewSource<OrderSource, OrderQueryContext, OrderLine>
{
    public IQueryable<OrderLine> CreateView(IQueryable<OrderQueryContext> query, QueryExecutionContext executionContext) =>
        query.Select(x => new OrderLine { Label = "#" + x.Number + " " + x.Item });
}
```

A view has its own paging, and parameters when it needs them; the caller sends them as `parameters`:

<!-- snippet: queries-view-parameters -->
```csharp
// A view with parameters: the caller supplies them with the query.
public sealed record LargeOrdersParameters : IQueryParameters
{
    [Range(1, 10)]
    [Description("The smallest quantity to include.")]
    public int MinimumQuantity { get; init; } = 5;
}

[QueryView(
    DisplayName = "Large orders",
    Description = "Orders of at least the given quantity.",
    DefaultSortField = nameof(OrderQueryContext.Number))]
[Pageable(DefaultSize = 10, MaxSize = 50)]
public sealed class LargeOrdersView
    : IQueryViewSource<OrderSource, OrderQueryContext, OrderQueryContext, LargeOrdersParameters>
{
    public IQueryable<OrderQueryContext> CreateView(IQueryable<OrderQueryContext> query, QueryExecutionContext executionContext)
    {
        var minimum = executionContext.TryGetViewParameters<LargeOrdersParameters>()?.MinimumQuantity ?? 5;
        return query.Where(x => x.Quantity >= minimum);
    }
}
```

## Delegated sources

<!-- snippet: queries-delegated -->
```csharp
// A delegated source answers the query itself: for data Kaleido cannot run as LINQ (another
// service's API, a search engine). Kaleido still validates the caller's query against the context.
public sealed record ShippingRateQueryContext : IQueryContext
{
    [Description("The carrier.")]
    [Filterable(FilterOperator.Equals)]
    public string Carrier { get; init; } = string.Empty;
}

public sealed record ShippingRate
{
    [Description("The carrier.")]
    public string Carrier { get; init; } = string.Empty;

    [Description("The price in euros.")]
    public decimal Price { get; init; }
}

public sealed record ShippingRateParameters : IQueryParameters
{
    [Required]
    [Description("The destination country, as an ISO code (NL, DE...).")]
    public string Country { get; init; } = string.Empty;
}

[QuerySource(
    DisplayName = "Shipping rates",
    Description = "Today's rates from the carriers' price service.")]
public sealed class ShippingRateSource
    : IDelegatedQuerySource<ShippingRateQueryContext, ShippingRate, ShippingRateParameters>
{
    public Task<QueryResult<ShippingRate>> ExecuteAsync(
        IQueryRequest<ShippingRateParameters> request,
        CancellationToken cancellationToken)
    {
        // In a real service: call the price service with the request's filter and paging.
        ShippingRate[] rates = request.ViewParameters?.Country == "NL"
            ? [new() { Carrier = "post", Price = 4.95m }, new() { Carrier = "courier", Price = 9.50m }]
            : [new() { Carrier = "post", Price = 12.00m }];

        return Task.FromResult(new QueryResult<ShippingRate>(rates.Length, 0, rates.Length, rates));
    }
}
```

Kaleido validates the caller's query against `ShippingRateQueryContext` first, then hands the request
(query and parameters) to the source, and returns its `QueryResult` **untouched**, paging included:
the order and the total are the downstream's. The outbound [`Kaleido.Queryable.Client`](../../src/Capabilities/Queryable/Kaleido.Queryable.Client/README.md) accepts the same `QueryRequest`/`QueryRequest<TParameters>` the source receives. Its HTTP implementation (#616) converts the CLR `QueryBody` with [`ToApiBody()`](../../src/Capabilities/Queryable/Kaleido.Queryable.Client/README.md) before sending; no caller must build `QueryApiRequest` or JSON filter values. Remote Queryable calls need an explicit target: configure `Kaleido:Client:Targets` with its `ServiceName`, `ServiceVersion` and `BaseUrl` origin for direct calls (app-only `/registry` read and verified startup cache; query uses the caller credential), or opt into central hydration with `AddRegistryHttpParticipation()` and a gateway BaseUrl. Local sources need neither.

## Who may query, and which rows

A source or view is a capability like a step: `KaleidoAuthorizationAttribute` narrows it to roles or
a policy, and the registry shows each caller only what it may query
([Callers and correlation](callers-and-correlation.md)). **Which rows** a caller may see is the
source's job: filter by the caller, read from `IKaleidoCorrelationContextAccessor`.

<!-- snippet: queries-caller -->
```csharp
// Record-level access is the source's job: this one returns only the calling customer's invoices.
public sealed record InvoiceQueryContext : IQueryContext
{
    [Description("The invoice number.")]
    [Sortable]
    public int Number { get; init; }

    [Description("The customer the invoice is for.")]
    public string Customer { get; init; } = string.Empty;

    [Description("The amount in euros.")]
    public decimal Amount { get; init; }
}

[QuerySource(
    DisplayName = "My invoices",
    Description = "The calling customer's invoices.",
    DefaultSortField = nameof(InvoiceQueryContext.Number))]
[Pageable(DefaultSize = 20, MaxSize = 100)]
public sealed class MyInvoicesSource(IKaleidoCorrelationContextAccessor correlation) : IQuerySource<InvoiceQueryContext>
{
    private static readonly InvoiceQueryContext[] Invoices =
    [
        new() { Number = 1, Customer = "ann", Amount = 20m },
        new() { Number = 2, Customer = "ben", Amount = 35m },
        new() { Number = 3, Customer = "ann", Amount = 12m },
    ];

    public IQueryable<InvoiceQueryContext> CreateQuery(QueryExecutionContext executionContext)
    {
        // The caller comes from the authenticated principal, never from a header or the query.
        var caller = correlation.Current.CallerName;
        return Invoices.Where(x => x.Customer == caller).AsQueryable();
    }
}
```

## Counting and listing on your database

Listing the page and counting the total is `IQueryContextExecutor<TView>`. Kaleido's default works
for any LINQ source but counts an async query by **reading every matching row**. On EF Core, use
this host-owned executor so a full page is counted with a provider-native `SELECT COUNT(*)` and
materialized asynchronously. An in-memory source in the **same** host still uses LINQ: EF Core's
async methods cannot run against its provider. Copy the compiled recipe into your host's namespace;
Kaleido does not depend on EF Core. Alongside a host-owned EF Core reference, use these imports:

<!-- snippet: queries-ef-core-imports -->
```csharp
using Kaleido.Queryable.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
```

<!-- snippet: queries-ef-core-executor -->
```csharp
/// <summary>Uses EF Core's async operators for EF queries and LINQ for other sources in the same host.</summary>
public sealed class EfCoreQueryContextExecutor<TView> : IQueryContextExecutor<TView>
    where TView : class
{
    /// <inheritdoc />
    public Task<int> CountAsync(IQueryable<TView> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return query.Provider is IAsyncQueryProvider
            ? EntityFrameworkQueryableExtensions.CountAsync(query, cancellationToken)
            : Task.FromResult(query.Count());
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TView>> ToListAsync(IQueryable<TView> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return query.Provider is IAsyncQueryProvider
            ? EfListAsync(query, cancellationToken)
            : Task.FromResult<IReadOnlyList<TView>>(query.ToList());
    }

    /// <inheritdoc />
    public IQueryable<TView> ApplyPage(IQueryable<TView> query, int size, int offset) =>
        query.Skip(offset).Take(size);

    private static async Task<IReadOnlyList<TView>> EfListAsync(IQueryable<TView> query, CancellationToken cancellationToken) =>
        await EntityFrameworkQueryableExtensions.ToListAsync(query, cancellationToken);
}
```

In your host, reference EF Core and register the open generic executor. The guide's basic in-memory
host does **not** register it. Kaleido's default executor uses `TryAdd`, so your registration wins
whether it runs before or after `AddQueryable()`:

<!-- snippet: queries-ef-core-registration -->
```csharp
services.AddSingleton(typeof(IQueryContextExecutor<>), typeof(EfCoreQueryContextExecutor<>));
```

The [provider-native execution notes](../architecture/capabilities/queryable-authoring.md#provider-native-async-execution)
include the measured full-page counts, and the compiled recipe is tested against both SQLite and
in-memory LINQ queries. This is a **consumer recipe**, not an extra Kaleido package or a new
Queryable client API.

## Queries as lookups

A step input the user cannot type (an id) names the query that supplies it with `[Lookup]`: UIs and
agents search that pinned `ServiceName`/`ServiceVersion` source as the caller, show the matches, and pass the chosen field; the Process publisher never runs the lookup
([Process authoring - Lookup inputs](../architecture/capabilities/process-authoring.md#lookup-inputs-ids-the-user-cannot-type)).

## Events

Every query writes a `QueryExecuted` event (outside any transaction; a failure to write it never
fails the query). See [Events and the outbox](events-and-outbox.md).

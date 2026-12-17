# Kaleido.Hosting.AspNet

`AddHosting()` is the one registration call for an HTTP capability service after `AddKaleido(...)`. It calls neutral `AddCapabilities()`, shared `AddHttp()`, installs the local `GET /registry` read, and installs Process/Queryable HTTP adapters for capabilities found in the configured scan assemblies. It does **not** choose a store, install a credential handler or configure the host's ASP.NET authentication middleware. A configured `Kaleido:Client:BaseUrl` also starts central participation for a host with callable Process/Queryable HTTP bindings, even without `AddClients()`; without BaseUrl the service remains local-only. The host still chooses stores explicitly and adds its own authentication/authorization.

After building the host, `app.MapKaleido()` maps this composed service's `GET /registry` and its installed service-local `/processes/...` and `/queryable/...` routes. `ServiceName`/`ServiceVersion` identify the service and pinned hand-offs, not a local URL prefix. These route groups alone receive Kaleido's filters and host conventions; unrelated host endpoints retain their own JSON, errors and headers. The local registry lists only this service version's registered capabilities and the HTTP bindings actually mapped by the composed host. It stays readable independently of the central authority, filters discovery by the authenticated caller's capability policies, and gives an unfiltered view to a caller satisfying the host's `Kaleido:Registry:LocalReaderPolicy` (or `KaleidoHostingOptions.LocalReaderPolicy` from code, overridden by configuration; see the [configuration reference](../../../../docs/CONFIGURATION.md)). Use an app-only service policy for that reader role, never a user's role. Its ETag is private and caller-specific when filtered. The host still enforces authorization on the execution endpoint.

```csharp
builder.Services.AddKaleido(builder.Configuration, new()
{
    ServiceName = "orders",
    ServiceVersion = "1",
    Assemblies = [typeof(Program).Assembly],
})
    .AddHosting()
    .AddSqliteProviders("orders");

app.UseAuthentication();
app.UseAuthorization();
app.MapKaleido();
```

For central discovery, configure `Kaleido:Client:BaseUrl`; the service keeps its local read and joins the authority when it publishes callable capabilities. `AddClients()` uses the hydrated full central Registry and never falls back to local reads when the authority is unavailable; calling `AddRegistryHttpParticipation()` explicitly remains supported. Local-only outbound clients use [`Kaleido.Clients`](../../Libraries/Kaleido.Clients/README.md) and require a known target service/version. Only central mode uses a gateway with versioned target-routing headers; direct clients use configured origins and published local paths. See [ADR 0056](../../../../docs/decisions/0056-service-local-registry-and-direct-targets.md).

[`Kaleido.Registry.Hosting`](../../../Capabilities/Registry/Kaleido.Registry.Hosting/README.md) registers the separate authority role with `AddCentralRegistry(registryOptions?)`; a dedicated authority host chooses its store and calls `app.MapKaleido()` to map only central HTTP endpoints. This composition never registers an authority for a capability-service host, and duplicate/mixed roles fail registration. A direct owner-registration host can still use `MapKaleido().MapProcess().MapQueryable()` with individually chosen `Add*` registrations; in that form the root maps nothing until the owner selects endpoints. Calling `MapProcess()` again on a composed `AddHosting()` root is a duplicate mapping error.

See [ADR 0050](../../../../docs/decisions/0050-explicit-http-host-mapping.md), [ADR 0053](../../../../docs/decisions/0053-versioned-local-registry-and-optional-central-participation.md), [ADR 0054](../../../../docs/decisions/0054-composed-client-and-http-host-entry-points.md) and the [HTTP transport map](../../../../docs/architecture/transports/http.md).

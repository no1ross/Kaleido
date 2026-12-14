# Kaleido.Transport.Contracts

This dependency-free project holds the **shared client/host data contract** for Kaleido's HTTP/JSON calls. It owns `KaleidoJsonOptions`, correlation and target headers, header sanitization, structured errors (`KaleidoErrorResponse`/`KaleidoError`/`KaleidoErrorCodes`) and the optional external `KaleidoHttpRoutePrefix` helper. The `Process/` and `Queryable/` folders hold their JSON request envelopes and fixed local path templates; `Registry/` holds the local/central fixed Registry URLs and version header. None of these shapes chooses a destination, maps an endpoint or executes a capability. The JSON wire remains camelCase with named enums, and published Registry V1 bindings remain `{ operation, method, path }`.

Only BCL dependencies belong here: no ASP.NET, `HttpClient`, neutral Process/Queryable runtime, Registry authority or capability client. `Kaleido.Transport.Client` owns outbound behavior; `Kaleido.Transport.AspNet` owns generic inbound filters. Process/Queryable host packages contribute Registry bindings only when their endpoints are installed; Queryable's CLR-to-JSON conversion lives in its client because it needs a neutral `QueryBody`.

See [transport boundaries](../../../docs/architecture/transports/http.md) and [ADR 0063](../../../docs/decisions/0063-transport-contracts-and-client-host-infrastructure.md).

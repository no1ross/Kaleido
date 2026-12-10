# Kaleido.Queryable.Json

This optional capability-owned helper converts JSON scalar values in query filters to the declared CLR field type. The HTTP adapter reads JSON directly; the gRPC adapter carries bounded JSON bytes only for application-defined dynamic values. Both can use this helper without making `Kaleido.Queryable`, every Queryable server or a future non-JSON transport depend on `JsonElement`. It does not choose routes, authorize callers, parse an entire query request or execute a query.

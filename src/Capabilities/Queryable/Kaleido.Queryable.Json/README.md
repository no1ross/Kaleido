# Kaleido.Queryable.Json

This optional capability-owned helper converts JSON scalar values in query filters to the declared CLR field type. `Kaleido.Queryable.Hosting` uses it at the inbound HTTP boundary without making the neutral `Kaleido.Queryable` runtime depend on `JsonElement`. It does not choose routes, authorize callers, parse an entire query request or execute a query.

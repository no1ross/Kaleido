# Kaleido.Observability.OpenTelemetry

Optional OpenTelemetry provider for Kaleido. Wires full observability (structured logs, distributed traces, metrics) into a Kaleido service in a single call, exporting via OTLP to any compatible backend (Elastic APM, Grafana, Honeycomb, Jaeger, Datadog, etc.).

> How this project fits into a whole service, with tested examples: the [consumer guide](../../../docs/guide/README.md). This README is the reference for the project.

## Quick start

```csharp
builder.Services
    .AddKaleido(builder.Configuration, new() { ServiceName = "myservice", ServiceVersion = "1", /* ... */ })
    .AddOpenTelemetry();   // ← this package
```

### Where the telemetry goes

Configure the export and the resource under `Kaleido:OpenTelemetry` (defaults < code options < configuration):

```json
{
  "Kaleido": {
    "ServiceName": "intake",
    "OpenTelemetry": {
      "Endpoint": "http://localhost:4318",
      "Protocol": "http/protobuf",
      "ServiceVersion": "1.0.0",
      "ResourceAttributes": "deployment.environment=Development"
    }
  }
}
```

| Setting | Effect | Default |
|---|---|---|
| `Endpoint` | OTLP collector base address; each signal's `/v1/traces`, `/v1/metrics`, `/v1/logs` is appended | `http://localhost:4318` |
| `Protocol` | Only `http/protobuf`; gRPC and other values fail startup with `otel_invalid_options` | HTTP/protobuf |
| `Headers` | `key=value,...` sent with every export (for example a backend's API key) | none |
| `ServiceVersion` | `service.version` | none |
| `ResourceAttributes` | further resource attributes, `key=value,...` | none |

The public `SectionName` and JSON section use the full `Kaleido:OpenTelemetry` path. See the [configuration reference](../../../docs/CONFIGURATION.md). The resource's `service.name` is the Kaleido `ServiceName` and `service.instance.id` its `InstanceId`; there is no second service name to keep in step.

**The standard OpenTelemetry keys win:** `OTEL_EXPORTER_OTLP_ENDPOINT` (or a signal's `OTEL_EXPORTER_OTLP_{SIGNAL}_ENDPOINT`), `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_SERVICE_NAME` and `OTEL_RESOURCE_ATTRIBUTES`, as environment variables or configuration keys. Standard global and signal-specific `OTEL_EXPORTER_OTLP_*_PROTOCOL` keys must select `http/protobuf` or startup fails; they cannot select gRPC even if another source selects HTTP. A deployment (a container, compose) overrides `appsettings.json` with them without a code change:

```
OTEL_EXPORTER_OTLP_ENDPOINT=http://your-backend:4318
```

## What `AddOpenTelemetry()` wires

| Signal | Instrumentation |
|---|---|
| Logs | `ILogger` -> OTLP (with formatted message + scopes) |
| Traces | Kaleido Process + Queryable + SQLite store + MCP adapter, plus ASP.NET Core + HttpClient -> OTLP |
| Metrics | Kaleido Process + Queryable + events + SQLite store + MCP adapter, plus ASP.NET Core + HttpClient + runtime -> OTLP |

Kaleido histogram instruments are registered with tuned explicit bucket boundaries (replacing the OTel defaults which are unsuitable for small integer values like step counts).

### Adding instrumentation

`AddOpenTelemetry(options, configureTracing, configureMetrics)` also takes hooks for extra sources (EF Core, SQL Client ...). They run after the built-in instrumentations and before the HTTP/protobuf OTLP exporter, and are not called when traces (or metrics) are switched off:

```csharp
builder.Services.AddKaleido(builder.Configuration, new() { /* ... */ })
    .AddOpenTelemetry(
        configureTracing: tracing => tracing.AddEntityFrameworkCoreInstrumentation(),
        configureMetrics: metrics => metrics.AddMeter("MyCompany.Billing"));
```

### Switching parts off

Everything is on by default. `KaleidoOpenTelemetryOptions` switches each part off - in code or under `Kaleido:OpenTelemetry` (defaults < code options < configuration), so operations can change it without a release:

| Option | Default | Off means |
|---|---|---|
| `Logs` | `true` | no OTLP log export; `ILogger` still writes to the host's other providers (console, Serilog, Seq ...) |
| `Traces` | `true` | no tracer provider, no trace export |
| `Metrics` | `true` | no meter provider, no metric export |
| `HostInstrumentation` | `true` | only Kaleido's own sources and meters - no ASP.NET Core, HttpClient or runtime instrumentation |

```csharp
builder.Services.AddKaleido(builder.Configuration)
    .AddOpenTelemetry(new() { Logs = false });   // traces + metrics over OTLP, logs go elsewhere
```

```json
{ "Kaleido": { "OpenTelemetry": { "HostInstrumentation": false } } }
```

With all three signals off, nothing is registered.

## What Kaleido measures

Kaleido emits telemetry only for what only Kaleido can observe: the Process and Queryable runtimes, the event outbox and relay, store providers and the MCP adapter ([ADR 0014](../../../docs/decisions/0014-kaleido-telemetry-only-what-kaleido-observes.md)). Host and transport statistics - request rates, status codes, latencies - come from the host's own instrumentation (ASP.NET Core, HttpClient), which `HostInstrumentation` adds for convenience. There is no Kaleido HTTP meter: Kaleido's error codes are in the response body and the logs.

## Granular API

For consumers managing their own OpenTelemetry setup:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t
        .AddKaleidoInstrumentation()   // all Kaleido ActivitySources
        .AddAspNetCoreInstrumentation()
        ...)
    .WithMetrics(m => m
        .AddKaleidoInstrumentation()   // all Kaleido Meters + tuned Views
        .AddAspNetCoreInstrumentation()
        ...);
```

Per area: `AddKaleidoProcessorInstrumentation()`, `AddKaleidoQueryableInstrumentation()`, `AddKaleidoSqliteInstrumentation()`, `AddKaleidoMcpInstrumentation()`.

### Telemetry names

This package references only Kaleido core, whose constants it uses directly (`ProcessorTelemetry`, `QueryableTelemetry`, `KaleidoEventTelemetry`). The names of optional projects (the SQLite store, the MCP adapter) are copied as internal constants so the package does not pull in EF Core or the MCP SDK; `Kaleido.Observability.OpenTelemetry.UnitTests` asserts every copy equals the owning project's constant.
## Provider model

Kaleido core (`Kaleido`) has **no dependency on OpenTelemetry packages**. Instrumentation is emitted via `System.Diagnostics.ActivitySource` and `System.Diagnostics.Metrics.Meter` (BCL). This package wires the OTel SDK to those BCL sources.

Future providers follow the same pattern: `Kaleido.Observability.<Technology>`.

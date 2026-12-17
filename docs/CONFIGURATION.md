# Configuration reference

Canonical preview configuration for #569 ([ADR 0066](decisions/0066-owner-scoped-configuration-paths.md)). The [annotated JSONC reference](guide/examples/kaleido-settings.jsonc) lists every bindable leaf; its mutually exclusive alternatives are **not** one deployable configuration. Choose a [host profile](guide/README.md#configuration-and-host-profiles) instead. In the table, `[]` represents each array item and `{name}` a dictionary entry. `TimeSpan` examples use the .NET configuration binder's `d.hh:mm:ss` format. Each row names its owning options type (and thus package), CLR type, default/required status, allowed values or interactions, validation code and safe example. Unless noted, a section is optional until its owner is registered. The precedence for every installed owner is **defaults < code < configuration**, overlaid on a copy; supplied options are not mutated (ADR [0030](decisions/0030-options-are-immutable-configuration-overrides-code.md)). Semantic failures stop startup with `KaleidoConfigurationException` and the listed area code; malformed typed binding can instead report `invalid_options`. Router targets are the exception to startup snapshots: their validated approvals reload live.

The OpenTelemetry public `SectionName` and its JSON section both use `Kaleido:OpenTelemetry`. Use an external secret provider for credentials, never a checked-in JSON example.

## Bindable leaf keys

| Key or pattern | Owner (package/type) | CLR type | Default / requirement, validation and interaction | Error code | Safe example |
| --- | --- | --- | --- | --- | --- |
| `Kaleido:ServiceName` | Kaleido / KaleidoServiceOptions | string | Required valid lowercase service name; root identity, not a client or MCP name. | `invalid_service_name` | `orders` |
| `Kaleido:ServiceVersion` | Kaleido / KaleidoServiceOptions | string | Required valid opaque version. | `invalid_service_version` | `1` |
| `Kaleido:DisplayName` | Kaleido / KaleidoServiceOptions | string? | null; human-readable metadata. | `invalid_options` | `Orders` |
| `Kaleido:Description` | Kaleido / KaleidoServiceOptions | string? | null; human-readable metadata. | `invalid_options` | `Processes orders` |
| `Kaleido:Server:AuthorizationMode` | Kaleido.Server / KaleidoServerOptions | enum | Authenticated; `Authenticated`, `ZeroTrust`, `None`. Authority `None` only in Development. | `invalid_authorization_mode` | `Authenticated` |
| `Kaleido:Server:DefaultAuthorization:Policy` | Kaleido.Server / KaleidoServerOptions | string? | null; service default, inherited only if a capability default is absent; incompatible with anonymous. | `conflicting_authorization` | `OrdersCaller` |
| `Kaleido:Server:DefaultAuthorization:Roles:[]` | Kaleido.Server / KaleidoServerOptions | string | empty list; role names, incompatible with anonymous. | `conflicting_authorization` | `orders-user` |
| `Kaleido:Server:DefaultAuthorization:AllowAnonymous` | Kaleido.Server / KaleidoServerOptions | bool | false; cannot combine with policy/roles. | `conflicting_authorization` | `false` |
| `Kaleido:Client:BaseUrl` | Kaleido.Transport.Client / KaleidoClientOptions | string? | null; required for central participation; absolute HTTP(S) gateway URL without embedded credentials, mutually exclusive with direct Targets. | `httpclient_invalid_options` | `https://registry.example.invalid` |
| `Kaleido:Client:Targets:[]:ServiceName` | Kaleido.Transport.Client / KaleidoDirectTargetOptions | string | empty list; valid exact target name, direct mode only; targets must be unique by name/version. | `httpclient_invalid_options` | `customers` |
| `Kaleido:Client:Targets:[]:ServiceVersion` | Kaleido.Transport.Client / KaleidoDirectTargetOptions | string | required per entry; valid exact target version. | `httpclient_invalid_options` | `1` |
| `Kaleido:Client:Targets:[]:BaseUrl` | Kaleido.Transport.Client / KaleidoDirectTargetOptions | string | required per entry; absolute HTTP(S) origin, no path, query, fragment or embedded credentials; verified app-only at startup. | `httpclient_invalid_options` | `https://customers.example.invalid` |
| `Kaleido:Client:OnBehalfOfCalls` | Kaleido.Transport.Client / KaleidoClientOptions | enum | Forward; `Forward` or `Exchange` (MCP requires Exchange and host handler). | `httpclient_invalid_options` | `Forward` |
| `Kaleido:Client:Resilience:Enabled` | Kaleido.Transport.Client / KaleidoResilienceOptions | bool | true; enable safe-read pipeline. | `httpclient_invalid_options` | `true` |
| `Kaleido:Client:Resilience:TotalTimeout` | Kaleido.Transport.Client / KaleidoResilienceOptions | TimeSpan | 30s; positive total bound across attempts and delays. | `httpclient_invalid_options` | `00:00:30` |
| `Kaleido:Client:Resilience:AttemptTimeout` | Kaleido.Transport.Client / KaleidoResilienceOptions | TimeSpan | 10s; positive per-attempt bound. | `httpclient_invalid_options` | `00:00:10` |
| `Kaleido:Client:Resilience:MaxRetryAttempts` | Kaleido.Transport.Client / KaleidoResilienceOptions | int | 3; nonnegative retry count, safe GET/HEAD only. | `httpclient_invalid_options` | `3` |
| `Kaleido:Client:Resilience:RetryDelay` | Kaleido.Transport.Client / KaleidoResilienceOptions | TimeSpan | 500ms; positive retry delay. | `httpclient_invalid_options` | `00:00:00.500` |
| `Kaleido:Client:Resilience:CircuitBreakerFailureRatio` | Kaleido.Transport.Client / KaleidoResilienceOptions | double | 0.5; ratio in (0, 1]. | `httpclient_invalid_options` | `0.5` |
| `Kaleido:Client:Resilience:CircuitBreakerMinimumThroughput` | Kaleido.Transport.Client / KaleidoResilienceOptions | int | 10; at least 2. | `httpclient_invalid_options` | `10` |
| `Kaleido:Client:Resilience:CircuitBreakerSamplingDuration` | Kaleido.Transport.Client / KaleidoResilienceOptions | TimeSpan | 30s; at least 500ms sampling window. | `httpclient_invalid_options` | `00:00:30` |
| `Kaleido:Client:Resilience:CircuitBreakerBreakDuration` | Kaleido.Transport.Client / KaleidoResilienceOptions | TimeSpan | 15s; at least 500ms open interval. | `httpclient_invalid_options` | `00:00:15` |
| `Kaleido:Process:IsEntryProcessor` | Kaleido.Process / KaleidoProcessOptions | bool | false; published entry-processor metadata. | `invalid_options` | `false` |
| `Kaleido:Process:IncludeFrameworkMessages` | Kaleido.Process / KaleidoProcessOptions | bool | false; external replies only. | `invalid_options` | `false` |
| `Kaleido:Process:DefaultAuthorization:Policy` | Kaleido.Process / KaleidoProcessOptions | string? | absent default inherits Server in Hosting; explicit capability override, not anonymous together. | `conflicting_authorization` | `OrdersWriter` |
| `Kaleido:Process:DefaultAuthorization:Roles:[]` | Kaleido.Process / KaleidoProcessOptions | string | absent default inherits Server; nonempty role names cannot combine with anonymous. | `conflicting_authorization` | `processor` |
| `Kaleido:Process:DefaultAuthorization:AllowAnonymous` | Kaleido.Process / KaleidoProcessOptions | bool | absent default inherits Server; explicit true excludes policy/roles. | `conflicting_authorization` | `false` |
| `Kaleido:Process:Http:IdempotencyRetention` | Kaleido.Process.Hosting / KaleidoProcessHttpOptions | TimeSpan | 24h; positive replay lifetime. | `invalid_http_options` | `1.00:00:00` |
| `Kaleido:Process:Http:IdempotencyLease` | Kaleido.Process.Hosting / KaleidoProcessHttpOptions | TimeSpan | 5m; positive admission lease; UnknownOutcomeRetention must be at least this lease. | `invalid_http_options` | `00:05:00` |
| `Kaleido:Process:Http:IdempotencyUnknownOutcomeRetention` | Kaleido.Process.Hosting / KaleidoProcessHttpOptions | TimeSpan | 7d; positive and at least IdempotencyLease. | `invalid_http_options` | `7.00:00:00` |
| `Kaleido:Queryable:DefaultAuthorization:Policy` | Kaleido.Queryable / KaleidoQueryableOptions | string? | absent default inherits Server in Hosting; policy excludes anonymous. | `conflicting_authorization` | `OrdersReader` |
| `Kaleido:Queryable:DefaultAuthorization:Roles:[]` | Kaleido.Queryable / KaleidoQueryableOptions | string | absent default inherits Server; role excludes anonymous. | `conflicting_authorization` | `reader` |
| `Kaleido:Queryable:DefaultAuthorization:AllowAnonymous` | Kaleido.Queryable / KaleidoQueryableOptions | bool | absent default inherits Server; explicit true excludes policy/roles. | `conflicting_authorization` | `false` |
| `Kaleido:Events:BatchSize` | Kaleido.Eventing / KaleidoEventOptions | int | 20; positive claim size. | `invalid_event_options` | `20` |
| `Kaleido:Events:MaxConcurrentPublishes` | Kaleido.Eventing / KaleidoEventOptions | int | 1; positive concurrency. | `invalid_event_options` | `1` |
| `Kaleido:Events:RelayHeartbeatInterval` | Kaleido.Eventing / KaleidoEventOptions | TimeSpan | 30s; positive. | `invalid_event_options` | `00:00:30` |
| `Kaleido:Events:RelaySeenWithin` | Kaleido.Eventing / KaleidoEventOptions | TimeSpan | 2m; longer than RelayHeartbeatInterval. | `invalid_event_options` | `00:02:00` |
| `Kaleido:Events:BacklogMaxAge` | Kaleido.Eventing / KaleidoEventOptions | TimeSpan | 5m; positive. | `invalid_event_options` | `00:05:00` |
| `Kaleido:Events:BacklogMaxCount` | Kaleido.Eventing / KaleidoEventOptions | int | 10000; positive. | `invalid_event_options` | `10000` |
| `Kaleido:Events:OutboxHealthFailureStatus` | Kaleido.Eventing / KaleidoEventOptions | HealthStatus | Degraded; `Degraded` or `Unhealthy`, never Healthy. | `invalid_event_options` | `Degraded` |
| `Kaleido:Events:Resilience:AttemptTimeout` | Kaleido.Eventing / KaleidoResilienceSettings | TimeSpan | 30s; positive publisher attempt timeout. | `invalid_event_options` | `00:00:30` |
| `Kaleido:Events:Resilience:MaxRetryAttempts` | Kaleido.Eventing / KaleidoResilienceSettings | int | 9; nonnegative durable retry count. | `invalid_event_options` | `9` |
| `Kaleido:Events:Resilience:RetryDelay` | Kaleido.Eventing / KaleidoResilienceSettings | TimeSpan | 1s; positive durable retry base (backoff capped). | `invalid_event_options` | `00:00:01` |
| `Kaleido:Events:Resilience:CircuitBreakerFailureRatio` | Kaleido.Eventing / KaleidoResilienceSettings | double | 0.5; ratio in (0, 1]. | `invalid_event_options` | `0.5` |
| `Kaleido:Events:Resilience:CircuitBreakerMinimumThroughput` | Kaleido.Eventing / KaleidoResilienceSettings | int | 5; at least 2. | `invalid_event_options` | `5` |
| `Kaleido:Events:Resilience:CircuitBreakerSamplingDuration` | Kaleido.Eventing / KaleidoResilienceSettings | TimeSpan | 30s; at least 500ms sampling window. | `invalid_event_options` | `00:00:30` |
| `Kaleido:Events:Resilience:CircuitBreakerBreakDuration` | Kaleido.Eventing / KaleidoResilienceSettings | TimeSpan | 30s; at least 500ms open interval. | `invalid_event_options` | `00:00:30` |
| `Kaleido:Registry:LocalReaderPolicy` | Kaleido.Registry.Hosting / local HTTP reader | string? | null; host ASP.NET policy admitting app-only unfiltered local reads; caller discovery remains filtered. | `invalid_options` | `LocalRegistryAppReader` |
| `Kaleido:Registry:Authority:RegistrantPolicy` | Kaleido.Registry.Server / KaleidoRegistryOptions | string? | null; required when authorization is enforced; app-only registration policy. | `invalid_options` | RegistryRegistrantApp |
| `Kaleido:Registry:Authority:RegistrantRolePrefix` | Kaleido.Registry.Server / KaleidoRegistryOptions | string | `Kaleido.Registrant.`; nonblank app-role prefix. | `invalid_options` | `Kaleido.Registrant.` |
| `Kaleido:Registry:Authority:Registrants:{name}:[]` | Kaleido.Registry.Server / KaleidoRegistryOptions | string | empty map; `{name}` valid service, nonempty list of nonblank allowed client IDs; fallback for IdPs without app roles. | `invalid_options` | `orders-app-id` |
| `Kaleido:Registry:Authority:ReaderPolicy` | Kaleido.Registry.Server / KaleidoRegistryOptions | string? | null; required with enforced authorization; unfiltered app-only central reads. | `invalid_options` | RegistryReaderApp |
| `Kaleido:Registry:Authority:Expected:[]:ServiceName` | Kaleido.Registry.Server / KaleidoRegistryExpectedService | string | empty list; valid service name, reports missing expected versions. | `invalid_options` | `orders` |
| `Kaleido:Registry:Authority:Expected:[]:Versions:[]` | Kaleido.Registry.Server / KaleidoRegistryExpectedService | string | required nonempty version list per expected service; valid versions. | `invalid_options` | `1` |
| `Kaleido:Registry:Authority:HeartbeatInterval` | Kaleido.Registry.Server / KaleidoRegistryOptions | TimeSpan | 10s; positive lease/poll cadence. | `invalid_options` | `00:00:10` |
| `Kaleido:Registry:Authority:MissedHeartbeats` | Kaleido.Registry.Server / KaleidoRegistryOptions | int | 3; positive. | `invalid_options` | `3` |
| `Kaleido:Registry:Authority:Retention` | Kaleido.Registry.Server / KaleidoRegistryOptions | TimeSpan | 24h; greater than HeartbeatInterval × MissedHeartbeats. | `invalid_options` | `1.00:00:00` |
| `Kaleido:Registry:Authority:Cache:KeyPrefix` | Kaleido.Registry.Server / KaleidoRegistryCacheOptions | string | `kaleido:registry`; nonempty, at most 900 characters; isolate environments sharing Redis. | `invalid_options` | `kaleido:registry:example` |
| `Kaleido:Registry:Authority:Cache:ViewTtl` | Kaleido.Registry.Server / KaleidoRegistryCacheOptions | TimeSpan | 1s; positive merged-view TTL; bounds multi-node router convergence with refresh cadence. | `invalid_options` | `00:00:01` |
| `Kaleido:Registry:Authority:Cache:ViewLocalTtl` | Kaleido.Registry.Server / KaleidoRegistryCacheOptions | TimeSpan? | null (use ViewTtl); if supplied positive and no greater than ViewTtl. | `invalid_options` | `00:00:01` |
| `Kaleido:Registry:Authority:Cache:CapabilitiesTtl` | Kaleido.Registry.Server / KaleidoRegistryCacheOptions | TimeSpan | 365d; positive immutable-build lifetime. | `invalid_options` | `365.00:00:00` |
| `Kaleido:Registry:Authority:Cache:CapabilitiesLocalTtl` | Kaleido.Registry.Server / KaleidoRegistryCacheOptions | TimeSpan? | null (use CapabilitiesTtl); if supplied positive and no greater than CapabilitiesTtl. | `invalid_options` | `365.00:00:00` |
| `Kaleido:Registry:Router:Targets:[]:ServiceName` | Kaleido.Registry.Router / KaleidoRegistryRouterTargetOptions | string | empty list; valid service name, unique paired with version; combined host only. | `invalid_options` | `orders` |
| `Kaleido:Registry:Router:Targets:[]:ServiceVersion` | Kaleido.Registry.Router / KaleidoRegistryRouterTargetOptions | string | required per entry; exact valid service version. | `invalid_options` | `1` |
| `Kaleido:Registry:Router:Targets:[]:BaseUrl` | Kaleido.Registry.Router / KaleidoRegistryRouterTargetOptions | string | required per entry; deployment-approved absolute HTTP(S) VIP origin, no credentials/path/query/fragment; prefer HTTPS. | `invalid_options` | `https://orders.example.invalid` |
| `Kaleido:Registry:Router:RefreshInterval` | Kaleido.Registry.Router / KaleidoRegistryRouterOptions | TimeSpan | 1s; positive route refresh cadence, at most one day. | `invalid_options` | `00:00:01` |
| `Kaleido:Mcp:Instructions` | Mcp / KaleidoMcpOptions | string? | null; inline instructions, mutually exclusive with InstructionsFile. | `mcp_invalid_options` | `Follow published steps.` |
| `Kaleido:Mcp:InstructionsFile` | Mcp / KaleidoMcpOptions | string? | null; host-local readable file, exclusive with Instructions; missing file has its own code. | `mcp_invalid_options` / `mcp_missing_instructions_file` | `instructions.txt` |
| `Kaleido:Mcp:AdditionalInstructions` | Mcp / KaleidoMcpOptions | string? | null; appended to resolved instructions. | `mcp_invalid_options` | `Ask before changes.` |
| `Kaleido:Mcp:MaxElicitationRounds` | Mcp / KaleidoMcpOptions | int | 5; nonnegative rounds (0 returns questions to the agent). | `mcp_invalid_options` | `5` |
| `Kaleido:Mcp:ToolListing` | Mcp / KaleidoMcpOptions | enum | All; `All` or `FrontDoor`. | `mcp_invalid_options` | `All` |
| `Kaleido:Mcp:ListedTools:[]` | Mcp / KaleidoMcpOptions | string | empty list; configured tool names when listing is selective. | `mcp_invalid_options` | `search_orders` |
| `Kaleido:Mcp:RequireConfirmation` | Mcp / KaleidoMcpOptions | bool | false; require confirmation for tool calls. | `mcp_invalid_options` | `false` |
| `Kaleido:OpenTelemetry:Logs` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | bool | true; enable OTLP logging. | `otel_invalid_options` | `true` |
| `Kaleido:OpenTelemetry:Traces` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | bool | true; enable tracing. | `otel_invalid_options` | `true` |
| `Kaleido:OpenTelemetry:Metrics` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | bool | true; enable metrics. | `otel_invalid_options` | `true` |
| `Kaleido:OpenTelemetry:HostInstrumentation` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | bool | true; include host runtime/ASP.NET/HttpClient instrumentation. | `otel_invalid_options` | `true` |
| `Kaleido:OpenTelemetry:Endpoint` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | Uri? | null; OTLP default localhost:4318; absolute HTTP(S) collector URL. | `otel_invalid_options` | `http://localhost:4318` |
| `Kaleido:OpenTelemetry:Protocol` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | string? | null (http/protobuf); only `http/protobuf`, no gRPC. | `otel_invalid_options` | `http/protobuf` |
| `Kaleido:OpenTelemetry:Headers` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | string? | null; OTLP key=value header list; put live credentials in a secret source, not JSON. | `otel_invalid_options` | `example=placeholder` |
| `Kaleido:OpenTelemetry:ServiceVersion` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | string? | null; optional telemetry resource version, not service identity. | `otel_invalid_options` | `1.0.0` |
| `Kaleido:OpenTelemetry:ResourceAttributes` | Kaleido.Observability.OpenTelemetry / KaleidoOpenTelemetryOptions | string? | null; OTLP resource key=value list. | `otel_invalid_options` | `deployment.environment=Development` |

## Outside the bindable Kaleido tree

`Kaleido:Http` currently has **no JSON-bindable leaf**: `KaleidoHttpServerOptions.TrustCorrelationIdentity` is a code-only delegate. Foundation `Assemblies` (required) and `TypeFilter` (optional) are code-only; `InstanceId` is generated. Choose stores, SQLite database/connection arguments, HTTP listener, TLS, ASP.NET authentication/policies and outbound credential handlers in host code. MongoDB/Redis named registrations resolve `ConnectionStrings:{name}` from host configuration; keep real connection strings in a secret store. These are not fabricated Kaleido keys. Standard `OTEL_*` configuration takes precedence over Kaleido OTLP settings, including protocol validation; never check in exporter headers with credentials. Registry V1 has no origin field. Server default authorization and Process/Queryable overrides are intentional inheritance, while Eventing and Client resilience share a value shape but **not** a section or defaults.

# Authorization

Kaleido never authenticates callers itself — the host owns authentication
(`AddAuthentication`/`UseAuthentication`, JWT, cookies, whatever). Kaleido consumes the
resulting principal via the transport and enforces one gate:

- **Capability authorization** — `KaleidoAuthorizationAttribute` on steps, query sources,
  and views narrows access with `Roles` / `Policy`, or opens it with `AllowAnonymous`.

Kaleido has **no case-level guardrails** ([ADR 0010](../decisions/0010-no-case-level-guardrails.md)):
see [Who may continue a process](#who-may-continue-a-process) and the [threat model](#threat-model-the-process-id-is-a-bearer-handle).

## The mode: `AuthorizationMode`

```csharp
services.AddKaleido(configuration, new()
{
    ServiceName = "orders",
    ServiceVersion = "1",
    Assemblies = [typeof(Program).Assembly],
}).AddServer(new()
{
    AuthorizationMode = KaleidoAuthorizationMode.ZeroTrust,
    DefaultAuthorization = new AuthorizationMetadata(Policy: null, Roles: ["staff"]), // optional service default
});
```

`Kaleido.Registry.AuthorizationMetadata` and `[KaleidoAuthorization]` are foundation declarations under `src/Core/Kaleido/Registry/`; the final transport-neutral `Kaleido.Server` project binds mode and service defaults through `AddServer()`. The host's transport still enforces the effective rule.

The service-wide mode and default can also be bound from `Kaleido:AuthorizationMode`, `Kaleido:DefaultAuthorization:Policy` and `Kaleido:DefaultAuthorization:Roles:0`. Process's separate optional default binds from `Kaleido:Process:DefaultAuthorization:*`; when absent, standalone Process uses an unspecified rule. Hosting's service-default inheritance remains a later owner.

**The default is `Authenticated`** ([ADR 0021](../decisions/0021-authenticated-by-default.md)): a host that never sets the
mode enforces an authenticated caller on every capability, and without an authentication scheme
it does not start (`authentication_not_configured`). Leaving capabilities open is a choice the host
states: `AuthorizationMode = None` (or `Kaleido:AuthorizationMode=None`).

| | `None` | `Authenticated` (default) | `ZeroTrust` |
|---|---|---|---|
| no rule (no attribute and no service default, or an empty attribute) | open | any authenticated caller | omitted from discovery and endpoint mapping; denied in generic execute |
| `Roles = "a,b"` | not enforced | authenticated + any of the roles | authenticated + any of the roles |
| `Policy = "p"` | not enforced | authenticated + policy | authenticated + policy |
| `Roles` + `Policy` | not enforced | both (AND) | both (AND) |
| `AllowAnonymous = true` | open | open to anonymous callers | open to anonymous callers |
| registry filtering | none (full registry) | per caller, same rules | per caller, same rules |
| route auth metadata | none (hosts without auth keep working) | attached | attached |
| no authentication scheme registered | not checked | startup error (`authentication_not_configured`) | startup error (`authentication_not_configured`) |

**Effective rule.** A capability's `[KaleidoAuthorization]` attribute, when present,
**replaces** `DefaultAuthorization` entirely (it is not merged). Without an attribute the
service default applies. An empty attribute (no `Roles`, `Policy` or `AllowAnonymous`)
overrides the default with "no rule". A query view without its own attribute uses its query
source's rule (the source's attribute, or the service default).

`None` is for samples, local development, and hosts without authentication; a startup
warning is logged. `Authenticated` treats undeclared capabilities as "any logged-in
caller". `ZeroTrust` exposes nothing without an explicit rule and logs a startup warning
listing the omitted capabilities. Production deployments use `ZeroTrust` on **every**
host, including any separately deployed registry aggregator: an aggregator that exposes caller-visible discovery must filter it per caller; leaving it at `None` returns everything to everyone. Ordinary OSS capability hosts need no aggregator or router ([ADR 0056](../decisions/0056-service-local-registry-and-direct-targets.md)).

`AllowAnonymous` cannot be combined with `Roles`/`Policy` — on an attribute or on
`DefaultAuthorization` — that fails at registration (`conflicting_authorization`).

**One authorization path: ASP.NET Core's (#574).** Kaleido has no authorization logic of its own.
A capability's declaration becomes an ASP.NET `AuthorizationPolicy` (an authenticated user, plus
`RequireRole` for its roles, plus its named policy), checked on `HttpContext.User` by
`IAuthorizationService` on every surface: the typed step and query routes attach it as endpoint
metadata, and generic execute (`POST /processes/execute`), resumes and registry/MCP discovery check
the same policy. So a role, a policy, and the host's own `IAuthorizationHandler`s and
`IClaimsTransformation` admit the same callers everywhere.
- Role values match as `ClaimsPrincipal.IsInRole` matches them: **ordinally** (case-sensitive),
  `Radiology` does not satisfy `radiology`, read from each identity's own `RoleClaimType`
  (`ClaimTypes.Role` by default; for example `roles` when the JWT handler keeps the token's claim names).
- A host that wants case-insensitive roles normalizes them in its own authentication (for example
  an `IClaimsTransformation`), or handles `RolesAuthorizationRequirement` itself.

**Who is authenticated.** A caller is authenticated when the host's authentication says so: the
principal's `Identity.IsAuthenticated`, never a header. A principal without a name - a subject-only
token, a client-credentials token for a service - is authenticated all the same, and its roles count
(#515). An unauthenticated principal is anonymous whatever claims it carries.

## Capability authorization

```csharp
[ProcessStep(DisplayName = "...", Description = "...")]
public sealed record CaptureMemberStep : IProcessStep;           // service default; Authenticated: any logged-in user

[ProcessStep(DisplayName = "...", Description = "...")]
[KaleidoAuthorization(Roles = "radiology")]
public sealed record ApproveStep : IProcessStep;                 // logged in + role

[ProcessStep(DisplayName = "...", Description = "...")]
[KaleidoAuthorization(AllowAnonymous = true)]
public sealed record AddItemToCartStep : IProcessStep;           // no login needed
```

When enforcing (`Authenticated` or `ZeroTrust`), requirements are applied to:

- per-step execute endpoints (`/processes/steps/{step}`) and per-source/view query
  endpoints, as endpoint metadata enforced by the host's auth middleware
- the multi-step `POST /processes/execute` handler: every submitted step is checked
  against its own declaration **before anything runs**, and the first denial rejects
  the whole request. Unknown step names and empty requests are checked as undeclared
  (authenticated caller in `Authenticated`, denied in `ZeroTrust`).
- the generic `POST /processes/execute` and `GET /processes/{id}` routes require an
  authenticated caller, unless the processor has an `AllowAnonymous` step (then they
  stay open for anonymous callers and the per-step checks above decide). Anonymous
  callers therefore don't see or reach them on a processor that needs a login
- discovery filtering: a service's `GET /registry` returns caller-visible capabilities only;
  processors whose steps are all filtered out are omitted. A separately deployed central
  authority has its own discovery endpoint. A trusted app-only local Registry read under
  `Kaleido:Registry:LocalReaderPolicy` returns unfiltered binding metadata to direct clients,
  not an authorization grant for their subsequent calls

**Caller-facing discovery and next-step choices never describe a step or query the caller may not use (#524).** The filtering goes
past the capability lists; recorded attempts remain visible to callers admitted to read the process state (#540):

- **Relationships:** a kept step's `dependencies`, `availableAfter` and `availableUntil` keep
  their shape and list only the steps the caller may run.
- **Next steps:** the execute, per-step and process-state responses list only the `availableSteps`
  the caller may run. A required step the caller may not run gives `requiredStep: null`, and
  available steps none of which the caller may run give an empty list; either way the response
  carries a `notice` (`pro_not_permitted`, "you do not have access to continue this process") that
  names no step, whatever the transport's message options. A Warning names the step for the
  operator: a caller who reached the process but may not continue it usually has the wrong roles.
  After a hand-off the next steps are the target's, as its registry publishes them to this host's
  client (#198), and they are checked here for the caller the same way, so hosts that hand off to
  each other share policy names. A step that registry does not have, or a registry this host cannot
  read, is left out with the same `notice`, and a Warning names it.
- **Lookups:** an input whose `[Lookup]` names a query the caller may not use keeps the input,
  without `lookup`, with a `notice` (`pro_not_permitted`), and a Warning names the query. The Process publisher records the pinned `ServiceName`/`ServiceVersion` lookup reference;
  it does not perform the query, require a direct target for UI-only lookups, or authorize the
  eventual search. The actual UI/API/agent consumer validates its target configuration and
  calls the published Queryable path with the caller's credential; the destination enforces
  access. An app-only unfiltered catalog read is not permission to execute the lookup. **Hosts that check each other's lookups must share policy names:** a policy is
  evaluated by its name on the host that checks.
- **State step summaries:** HTTP `GET /processes/{processId}` and gRPC `GetState` omit a never-run
  `steps[]` entry if its step is not published for this service version, this caller cannot run it,
  or any step named by its `availableUntil` relationship completed. A permitted step may therefore
  disappear after its window closes even when authorization is unchanged. An entry with a recorded
  execution attempt (`FirstExecuted`, or a non-pending status on a legacy row) remains visible,
  including after its permission or definition changes or its availability closes. Filtering is
  caller-scoped; it does not change stored process state or invent a `pro_not_permitted` notice for
  hidden history alone (#540).
- **Kept on purpose:** a source the caller may not query directly stays listed without its URL
  while the caller may use one of its views.

Denials follow standard ASP.NET Core behavior: the host's authentication scheme
produces the response. Endpoint-metadata denials go through ASP.NET's default
authorization result handler; runtime denials (`KaleidoAuthorizationException`) are
turned into `HttpContext.ChallengeAsync()` (**401**, unauthenticated) or `ForbidAsync()`
(**403**, authenticated but denied) by `KaleidoExceptionEndpointFilter`. So a bearer scheme sends
`WWW-Authenticate`, a cookie scheme redirects, and so on. Kaleido does not replace the
host's authorization result handler and writes no Kaleido body for 401/403.

## Who may continue a process

Kaleido has no case-level guardrails. Whether a user may open or continue a particular
case is a business/data-level authorization concern of the underlying systems. Kaleido's
security role is limited to:

- knowing the caller's identity;
- checking the roles and policies declared on the step or query being called.

So a process may be continued by a different caller than the one who started it — e.g. a
case started through an IVR, taken over by a rep on the phone, finished by the provider in
a portal — subject only to each step's declared roles/policies. A caller the next step does
not admit is still refused (401/403).

`ProcessContext.CreatedBy` is captured at process creation from
`KaleidoCorrelationContext.Caller` (transport-supplied, post-auth — see
[`CORRELATION.md`](correlation.md)) as a **tag only** (created by), like `UpdatedBy` and the step tags ([caller tags](correlation.md#caller-tags-tagging-only)); none is ever
enforced. There is no transfer endpoint.

Keep call identity out of user roles: a service-to-service hop should identify the calling
service with a separate claim (evaluated by a policy), not by adding a role to the
forwarded user.

## Threat model: the process id is a bearer handle

Because there are no case-level guardrails, a process id works like a capability URL: **whoever
knows it, and passes the capability checks above, can read and continue that process.**

**What the id grants.** With a process id (`X-Kaleido-Process-Id`, the `{processId}` route value, or
the MCP `processId` argument) a caller can:

- read the process state, `GET /processes/{processId}` (MCP `get_process_state`): its
  state, caller-filtered required/available steps and never-run step summaries, **recorded attempt
  summaries even for steps the caller may not run**, and who created and last changed the process
  and visible steps (`CreatedBy`, `UpdatedBy`, `StartedBy`, `LastUpdatedBy`: caller names and ids);
- continue it with any step that the step's own `[KaleidoAuthorization]` admits for that caller.

The route needs an authenticated caller when enforcing (or none, when the processor has an
`AllowAnonymous` step); the process's creator is never compared with the caller. Ids are random
GUIDs, so they cannot be guessed, but they are **not secrets**: treat them as identifiers that grant
access, not as proof that the caller belongs to the case.

**Where the id is exposed.** Anyone who can see these can use the id:

- HTTP: response bodies, the echoed `X-Kaleido-Process-Id` response header, and the same header
  Kaleido's clients forward on every downstream call made for the process
  ([`CORRELATION.md`](correlation.md));
- telemetry: the `kaleido.process.id` tag on the Processor, Queryable, HTTP, MCP and context-store
  activities;
- logs: Debug-level runtime and store messages, and the Warning for a concurrent change (409);
- events: the context of every process event handed to `IEventPublisher`;
- AI agents: through the MCP adapter, the id is a tool argument and result, so it reaches the model
  and its provider.

Restrict who can read traces, logs and event streams accordingly, and keep ids out of URLs that are
shared or indexed.

**Where to enforce case access.** Kaleido does not decide who may work on a case (ADR 0010); the
implementer does, with these hooks:

- **Step handlers.** A handler knows the process (`ProcessStepContext.ProcessId`) and the caller
  (`IKaleidoCorrelationContextAccessor.Current.Caller`). It can look the case up in its own data and
  refuse a caller who may not touch it (`Reject(...)`, or a validation error), before changing
  anything.
- **The routes.** `MapKaleido()` returns an `IKaleidoHttpEndpointBuilder` and maps no endpoints until the host explicitly chooses them, so a host can add an ASP.NET Core
  authorization policy to only those selected groups (`app.MapKaleido().MapProcess().MapQueryable().RequireAuthorization("case-access")`).
  Its handler can read the process id from the route value or the request header and check the
  case. This is the only place that also guards **reading** state, where no handler runs.
- **The store.** A host can register its own `IProcessContextStore` (or wrap the one it uses) that
  refuses to load a process for a caller who may not see it; this applies to every surface,
  including the MCP adapter, whose calls reach the services as the caller.

Adding a check in one of these places is a business rule of the implementer; Kaleido stays
mechanism-only ([ADR 0001](../decisions/0001-process-engine-not-decision-maker.md)).

## Evaluation

The HTTP transport evaluates (#574): `KaleidoServiceOptions.AuthorizationMode` decides whether a
declaration is enforced (`None`: everything is allowed; `AllowAnonymous`: allowed; undeclared: an
authenticated caller in `Authenticated`, denied in `ZeroTrust`), and ASP.NET's `IAuthorizationService`
decides the rest, on `HttpContext.User`. Core carries the declarations (`AuthorizationMetadata`) and
no rule of its own: it never sees roles. A `Policy` name the host does not define is treated as not
allowed (logged once), so a host filtering another service's capabilities (the control registry, MCP)
need not define every policy they name.

The gRPC capability servers and Registry discovery use the same neutral Registry V1 access interpreter and a separate shared [`Kaleido.Grpc.Server`](../../src/Transports/Grpc/Kaleido.Grpc.Server/README.md) ASP.NET policy gate. It receives the authenticated gRPC call's `ClaimsPrincipal` explicitly, combines declared roles and named policies as HTTP does, and denies unknown policy names rather than treating them as a grant or throwing a 500. Unfiltered local Registry `Read` stays restricted to a trusted app-reader policy; a separate local gRPC `Discover` operation applies caller filtering. Central gRPC `GetRegistry` returns the full view to app readers and a caller-scoped V1 view to others. Neither discovery result grants permission to invoke the published Process or Queryable endpoint.

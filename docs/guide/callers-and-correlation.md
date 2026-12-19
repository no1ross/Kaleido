# Callers and correlation

Who may call what, which credential a service uses when it calls another one, and how one user
action is followed across services. The examples continue the orders service
(`docs/guide/examples/Callers`); a test runs the authorization rules.

## Authentication is the host's; authorization is declared

Kaleido never authenticates: the host does (`AddAuthentication`, JWT, cookies), and Kaleido reads the
resulting principal. Each step, source and view is a **capability**, and `AuthorizationMode` says
what a capability without a rule means:

| Mode | A capability without a rule | Roles / policy rules |
| --- | --- | --- |
| `None` | open in Development only; mapping fails elsewhere | not enforced (local evaluation only) |
| `Authenticated` (default) | any signed-in caller | enforced |
| `ZeroTrust` | not published, not callable | enforced |

<!-- snippet: callers-rule -->
```csharp
// Only managers may refund. The other capabilities have no rule: under the default mode
// (Authenticated) any signed-in caller may use them.
[ProcessStep(
    DisplayName = "Refund order",
    Description = "Refunds the shipped order.",
    Destructive = true,
    External = true)]
[AvailableAfter<ShipOrderStep>]
[KaleidoAuthorization(Roles = "manager")]
public sealed record RefundOrderStep : IProcessStep;
```

What the test shows, under `Authenticated`:

| Caller | Registry | Calls |
| --- | --- | --- |
| anonymous | - | **401** |
| signed in, role `clerk` | every step and source, **without** Refund order | Refund order: **403** |
| signed in, role `manager` | everything, Refund order included | Refund order runs |

The MCP adapter builds each caller's tools from that caller's registry. The full rule table
(`Roles`, `Policy`, `AllowAnonymous`, a service default): [AUTHORIZATION](../architecture/authorization.md),
[ADR 0021](../decisions/0021-authenticated-by-default.md).

**A process id is not a permission.** Any caller the capability rules admit, holding a process id, can
continue that process (the test: Ben confirms Ann's order); Kaleido has no case-level guardrails
([ADR 0010](../decisions/0010-no-case-level-guardrails.md)). Which records a caller may touch is your
handlers' and sources' job: [Queries - Who may query, and which rows](queries.md#who-may-query-and-which-rows),
[threat model](../architecture/authorization.md#threat-model-the-process-id-is-a-bearer-handle).

## Policy inventory: what the consumer defines

Kaleido does not choose an identity provider, supply named host policies, or define an
administrator. The host authenticates each request and defines its own ASP.NET policies; a policy name on
a capability or Registry setting refers to **that host's** policy definition. Access to a particular
business record remains the handler's or source's decision, not a Kaleido policy. These are the
framework's current gates:

| Gate and protected surface | Principal that may pass | Consumer declaration and when checked |
| --- | --- | --- |
| Capability step, query source or view; generic execution, state and caller-filtered discovery | An authenticated user or app satisfying the declared roles and named policy; `AllowAnonymous` only when explicitly declared | `[KaleidoAuthorization]` overrides `Kaleido:Server:DefaultAuthorization`, or the optional `Kaleido:Process:DefaultAuthorization` / `Kaleido:Queryable:DefaultAuthorization` when set. The mode is `Kaleido:Server:AuthorizationMode`: default `Authenticated`, explicit-rule-only `ZeroTrust`, or `None` in Development only. Kaleido checks the effective ASP.NET policy for the incoming caller, including each step of a multi-step request. |
| Service-local `GET /registry`, **unfiltered** catalog for direct app readers | A service app the host permits to read all local bindings | Optional `Kaleido:Registry:LocalReaderPolicy` (or `AddLocalRegistryHttpServer(readerPolicy)`). Without it, the response is caller-filtered; the policy is not an invocation grant. A configured but unknown policy does not grant an unfiltered catalog. |
| Central `POST /registry/instances`, heartbeat and deregistration | A service app admitted to **write** by the authority host; then only service names granted by its roles or map | `Kaleido:Registry:Authority:RegistrantPolicy` is required when the authority enforces authorization. Additionally, the principal must carry `Kaleido.Registrant.{service}` (customizable with `RegistrantRolePrefix`) **or** its token-derived app identifier (`azp`/nearest `act`, else subject) must be listed under `Kaleido:Registry:Authority:Registrants:{service}`. The second check scopes which service it may register, renew or remove. |
| Central `GET /registry`, **unfiltered** catalog, plus `/registry/status`, `/registry/availability` and `/registry/capabilities` | A service app admitted to **read** by the authority host | `Kaleido:Registry:Authority:ReaderPolicy` is independently required with enforced authorization. Without this permission, the root `/registry` returns only capabilities allowed to the incoming caller; the other three reads refuse the call. This policy does not authorize registration. |
| MCP `/mcp` entry | A caller authenticated as the MCP host requires | The host chooses `.MapKaleidoMcp().RequireAuthorization()` and its authentication/challenge scheme. Tool discovery and calls still apply each capability's rule to the caller. `OnBehalfOfCalls=Exchange` controls which token goes downstream; it is **not** an authorization policy. |
| `/health/live` and `/health/ready` | Anyone | Always anonymous: liveness runs no checks; readiness runs only `ready`-tagged checks. These are not admin endpoints and disclose no detailed provider state. |

**Two separate authority privileges, no framework defaults.** Do not give every Registry reader
permission to register instances. Define `ReaderPolicy` and `RegistrantPolicy` independently in the
authority host's `AddAuthorization` setup, with service-app-only requirements derived from its
validated token. A host *can* deliberately point both names at the same ASP.NET policy; Kaleido
does not silently do that or grant a registrant scope from reader access. The local reader policy
is separate because a service's own catalog is not the central authority. No Kaleido `AdminPolicy`,
admin route or admin UI exists.

**Missing settings versus missing policy definitions.** `AddControlRegistry()` rejects an empty
`RegistrantPolicy` or `ReaderPolicy` name under `Authenticated`/`ZeroTrust`; the optional local reader
name must not be blank if configured. Kaleido does not ask an identity provider or Registry
authority whether an ASP.NET policy exists at startup: hosts may provide custom policy providers.
Names are resolved when a request arrives. A missing definition is a host configuration error,
not permission to return an unfiltered catalog. A *remote* service's published capability policy
may be unknown to the host filtering discovery; it is logged and that capability is hidden, not
silently granted. Define shared capability policy names on each host that must check them.

### Provider examples are host claim mappings, not Kaleido integrations

The policy names and app roles below are illustrative, **not defaults**. In all three cases the host
first validates the token's issuer, signature, audience and lifetime; it maps claims using its JWT
handler or `IClaimsTransformation`, sets the identity's `RoleClaimType`, and uses ASP.NET policies
that distinguish an **app-only** credential from a user credential. A client ID alone is not proof
of an app-only grant. Assign a service app its separate reader and/or registrant access as needed;
for `orders` registration it also needs `Kaleido.Registrant.orders`, or the host's explicit
`Registrants:orders` client-ID fallback. The signed test issuer reserves `client_id` for app-only
tokens, so the Registry fixture can require it; a production host must enforce its own provider's
validated app-only grant, not infer it from an arbitrary client-ID claim. A user with the
`manager` role may run the guide's `RefundOrderStep` above, but must not gain Registry app
privileges from that role. Capability `Roles` match case-sensitively; the registrant role
prefix and service names compare without case.

| Identity provider example | Host-side normalization of a validated token | Host-defined policy example |
| --- | --- | --- |
| Entra ID | Map app-role `roles` to the identity's role claims; use v2 `azp` as the actor, or explicitly map a v1 `appid` to `azp` **in the host** when that token shape is selected. Kaleido itself never reads `appid`. | Define RegistryReaderApp for validated app-only tokens with a reader app role and RegistryRegistrantApp for app-only tokens with a registrant app role. Give only the intended service app `Kaleido.Registrant.orders`. |
| Okta | When its validated client-credentials token uses `cid`, map that client ID to `azp` (and to a host-owned client-ID claim if using `Registrants`); map the configured groups/role claim to the identity's role claims. | Keep the same two policy names, but express their app-only and reader/registrant requirements using the Okta claims the **host** has validated and normalized. Map the UI's user roles separately for capability policies. |
| Keycloak | Use `azp` when issued for the client and map the roles the host chooses from `realm_access` or `resource_access` into role claims; map a client ID for the fallback map only from a validated app token. | Configure distinct service-account reader and registrant policy requirements on the authority; give only the registering service its `Kaleido.Registrant.orders` role (or its explicit client-ID fallback). User realm/client roles can satisfy the capability's `manager` declaration without admitting Registry writes. |

Each authority configures `Kaleido:Registry:Authority:ReaderPolicy` and `RegistrantPolicy` with
the *names* of its host policies. Each capability service optionally configures
`Kaleido:Registry:LocalReaderPolicy` for its own app-only catalog readers. The gateway or MCP edge
exchanges a user token for the platform audience where required; internal user calls forward that
user token, while a service's own Registry calls use the host's app-only credential. None of these
claim mappings or policy definitions belongs in Kaleido's runtime.

## Which token a service sends

When a service calls another Kaleido service (a handler or delegated source using a Kaleido client,
the MCP adapter calling for a user), a call made **for a caller** and the service's **own** calls
(direct local `/registry` reads with a trusted app-only credential, or central refresh/heartbeat and health probes when opted in) carry different tokens (#574,
[client README](../../src/Transports/Kaleido.Transport.Client/README.md)). A call made for a caller is set by
`Kaleido:Client:OnBehalfOfCalls`, a setting, not a token:

| `Kaleido:Client:OnBehalfOfCalls` | A call made for a caller carries | The service's own calls carry |
| --- | --- | --- |
| `Forward` (default) | the caller's token, unchanged | what your handlers set, e.g. a client-credentials token |
| `Exchange` (required on an MCP host) | the token your handler exchanged for the caller, never the inbound one | the same |

An anonymous caller's calls carry nothing, whatever your handlers set. Your handlers are standard
`DelegatingHandler`s on the Kaleido clients, from any library; `KaleidoCallContext.Of(request)` tells
them which call it is and gives them the caller's token to exchange:

<!-- snippet: callers-credentials -->
```csharp
// A standard DelegatingHandler on the Kaleido clients: for a call made for a caller, the caller's token
// exchanged for one the services accept. Kaleido tells it which call it is; the service's own calls are
// left to the host's other handlers (e.g. a client-credentials token).
public sealed class TokenExchangeHandler(ITokenExchange exchange) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = KaleidoCallContext.Of(request);

        if (call.Purpose == KaleidoCallPurpose.OnBehalfOfCaller && call.CallerAuthorization is { } authorization)
        {
            request.Headers.Remove("Authorization");
            request.Headers.TryAddWithoutValidation("Authorization", await exchange.ExchangeAsync(authorization, cancellationToken));
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
```

This snippet opts into central Registry over one configured gateway BaseUrl. For direct mode, instead configure `Kaleido:Client:Targets` with each service/version/BaseUrl origin and use `AddClients()` without `AddRegistryHttpParticipation()` ([ADR 0056](../decisions/0056-service-local-registry-and-direct-targets.md)).

<!-- snippet: callers-credentials-registration -->
```csharp
// Exchange mode: a caller's call never carries the inbound token.
services.AddKaleido(configuration, new() { ServiceName = "orders", ServiceVersion = "1", Assemblies = [typeof(TokenExchangeHandler).Assembly] })
    .AddKaleidoClientHandler<TokenExchangeHandler>()
    .AddRegistryHttpParticipation(new() { OnBehalfOfCalls = KaleidoOnBehalfOfCalls.Exchange })
    .AddProcessHttpClient()
    .AddQueryableHttpClient();
```

With `Exchange`, a call for a caller that carries no token, or the inbound one unchanged, is refused
before it is sent (`httpclient_caller_token_not_exchanged`).

## Following one action across services

Every call carries correlation headers; Kaleido reads them on the way in, passes them to your handlers
and sources, stamps them on the way out, and puts them on logs, traces and events
([CORRELATION](../architecture/correlation.md)):

A user call from a UI is exchanged **once at the outside edge** (or issued for the platform
there), then forwarded unchanged between services. The gateway strips outside caller-chain
headers; only the platform adds the chain it records:

```mermaid
sequenceDiagram
    autonumber
    participant U as User in Pega UI
    participant G as Platform gateway
    participant I as Intake
    participant R as Radiology
    U->>G: UI user token
    G->>G: Exchange to platform audience; strip outside caller-chain header
    G->>I: Platform user token (azp Pega), request id r1
    I->>R: Same platform token, request id r1, caller chain [Pega, Intake]
    R-->>I: Authorized response (token validated locally)
    I-->>G: Result for the same user
```

MCP is an edge: an agent's token is **for MCP**, and an MCP host must configure `Exchange`
with a host-owned token-exchange handler before calling platform services:

```mermaid
sequenceDiagram
    autonumber
    participant A as Agent
    participant M as MCP adapter
    participant I as Intake
    participant R as Radiology
    A->>M: Tool call with token for MCP
    M->>M: Host handler exchanges to platform user token
    M->>I: Platform token, request id r1, origin mcp, caller chain [Agent, MCP]
    I->>R: Same token and request id; process id p1; chain [Agent, MCP, Intake]
    R-->>I: Answer
    I-->>M: Answer for process p1
    M-->>A: Tool result
```

Service-owned calls use a **different app-only token** from the host's standard client-credential
handler; they never turn into user calls:

```mermaid
sequenceDiagram
    autonumber
    participant I as Intake service
    participant H as Host credential handler
    participant G as Platform gateway
    participant R as Registry authority
    I->>H: Register instance / heartbeat / read authority (ServiceOwn)
    H->>G: Add cached app-only token for Intake
    G->>R: App-only token over HTTPS
    R->>R: Validate audience and Reader/Registrant app policy
    R-->>I: Registry lease or catalog
```

| Header | Kind | Meaning |
| --- | --- | --- |
| `X-Kaleido-Request-Id` | end to end | the user action; generated when missing |
| `X-Kaleido-Process-Id` | end to end | the process the call belongs to |
| `X-Kaleido-Origin` / `X-Kaleido-Origin-Tool` | end to end | the front door (`mcp`) and the tool; informational, never an authorization input |
| `X-Kaleido-Calling-Processor` / `X-Kaleido-Calling-Step` | this hop | the step that made the call |
| `X-Kaleido-Caller-Chain` | bounded end-to-end path | a JSON array of application hops; accepted only from `Kaleido:Http:CallerChain:TrustedNetworks` (loopback in Development), otherwise restarted from the authenticated token's `azp` or nearest `act`; never authorization evidence |

The caller's identity is never read from headers: it comes from the authenticated principal, and
handlers and sources read it from `IKaleidoCorrelationContextAccessor` (`CallerName`, `CallerId`,
`CallerActor`, `CallerChain`). Kaleido appends its service name on outbound calls, but the chain is
an informational audit record, not proof: the platform gateway must strip caller-chain headers
from outside requests. Who may do what is ASP.NET's authorization, on the principal itself.

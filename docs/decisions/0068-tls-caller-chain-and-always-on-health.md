# 0068. Require secured HTTP, record a trusted-network caller chain and always map health

- **Status:** Accepted
- **Date:** 2026-12-18
- **Related:** #574, #565, #571, ADR 0022, ADR 0027, ADR 0038, ADR 0067

## Context

The first part of #574 made ASP.NET the sole capability authorizer and gave hosts a standard
`DelegatingHandler` for service-own credentials or user-token exchange. It retained the canonical
`Kaleido:Client:OnBehalfOfCalls` setting: `Forward` by default and `Exchange` for MCP. The remaining
transport still only warned about HTTP, the caller's acting application was one per-hop claim,
and hosts could omit or map unprotected health endpoints themselves. None of these reliably
expressed the platform's transport, audit and operational boundary.

## Decision

1. **One secured transport policy.** `Kaleido:Http:Transport` defaults to `RequireHttps` in every
   environment, including loopback and Development. It rejects insecure configured outbound
   gateway/direct targets and combined-router destinations and checks effective inbound listener
   addresses after binding. `SecuredByPlatform` is the only explicit opt-out, for a platform that
   secures the hop outside Kaleido (for example a mutually authenticated mesh). The host owns
   certificates, Kestrel configuration and authentication. This supersedes ADR 0027's warn-only
   cleartext decision; the transport policy is not an identity-provider choice.
2. **One ASP.NET authorization path.** Capability and central Registry hosts refuse
   `AuthorizationMode.None` outside Development. Development may opt in to `None` for local
   evaluation; production uses the host's ASP.NET authentication and capability policies as
   established in ADR 0038.
3. **A bounded informational caller chain.** The authenticated token's `azp`, otherwise its nearest
   `act` subject, starts the chain; provider-specific `appid` is not inferred. On each outbound
   Kaleido call the service appends its own name to `X-Kaleido-Caller-Chain`. An inbound JSON chain
   is accepted only for authenticated requests from `Kaleido:Http:CallerChain:TrustedNetworks`
   (none by default outside Development; loopback in Development). Untrusted or malformed chains are discarded and
   restarted from the token, with a generic warning that never logs a credential. A bounded
   chain is recorded in correlation, events and tracing, **never used to authorize**. The outside
   gateway strips caller-chain headers; configured trusted networks identify platform peers,
   not a substitute for validating bearer tokens.
4. **No health off switch.** HTTP hosts map anonymous, configurable `/health/live` and
   `/health/ready` endpoints automatically. Liveness runs no checks; readiness runs only checks
   tagged `ready`. A dependency may be Unhealthy in the host's full health report without making
   an unrelated capability unready (ADR 0067). Paths cannot overlap each other or Kaleido APIs.
5. **The already-shipped credential model stays.** A service-own call uses a host-supplied app
   credential; a user call forwards its inbound token by default or requires an exchanged token
   from the host's handler. MCP requires Exchange. `Kaleido:Client:OnBehalfOfCalls` remains the
   canonical setting from ADR 0038 and ADR 0066; no `CallerTokens` alias is introduced.

## Consequences

Hosts that intentionally use HTTP, including local TestServer fixtures, opt in explicitly to
`SecuredByPlatform` or configure HTTPS listeners and destinations. Invalid transport and health
configuration fails before serving; an insecure effective listener fails startup. Health paths
and caller-chain networks are host-owned configuration, not Registry V1 metadata. Existing
persisted event types and capability Registry wire shapes are unchanged, but new events include
an informational ordered caller chain. The framework work is verified with real JWT-backed
functional tests; adoption in the separate PriorAuth sample is tracked by its own repository
issues and is not a framework PR prerequisite (owner decision on #574).

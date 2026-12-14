# Build an HTTP consumer

A browser UI, Pega flow or partner backend can consume Kaleido without using the .NET clients or MCP adapter. The service's [Registry V1](../registry/v1/README.md) describes *possible* steps, input fields, lookups and HTTP operations. A [Process](processes.md) response says which step names this particular instance requires or offers *now*. Join those two sources of information; neither is a substitute for the other.

The [PriorAuth sample](https://github.com/no1ross/Kaleido-Samples-PriorAuth) illustrates a useful UI division of work: RegistryCatalog loads descriptions, ProcessRegistry indexes steps, ProcessService executes and resumes, InformationRequestForm renders runtime questions, and IdempotentExecuteService owns one key across retries. The checked-out sample UI still models an older Registry/Process wire shape with step `executeUrl` fields, a router aggregate and a `requiredStep` object. **Adapt those responsibilities to the current V1 contract below; do not copy its older DTOs or URLs into a new consumer.** The [synthetic PriorAuth V1 fixture](../registry/v1/README.md#status-errors-and-future-versions) is illustrative, not a captured catalog from the running sample.

## 1. Choose a trusted destination and read the Registry

Configure an approved HTTP(S) **origin for each service name and exact version** in your own backend or deployment configuration. A service's local `GET /registry` returns one V1 document: `contract`, `snapshot`, `services[]` and `diagnostics`. Pin `X-Kaleido-Registry-Contract-Version: 1.0` and reject another contract instead of interpreting it as V1. The Registry supplies **service-relative** `bindings[].method` and `bindings[].path`, never a destination origin. Require a safe root-relative published path, resolve it against the configured origin and verify the resulting URL stays on that origin; do not trust a destination URL from a Registry document or guess a version-prefixed route. The optional central authority can supply an aggregate instead, but its logical routes are not backend addresses ([deployment](deployment.md#several-instances)).

For an ordinary caller, the host filters the document using its authenticated principal. In the **current** implementation, denied Process steps and Queryable sources/views are omitted, and initial steps, step-relationship references, bindings and inaccessible lookups are pruned or redacted. This supersedes the older #524 wording about relationship summaries still naming denied steps. Absence is not proof that a step never exists; presence is not permission to invoke it. The destination checks authorization again. A trusted backend may separately use the host's app-only local reader policy for an unfiltered routing catalog, but must never serve that full copy unchanged to an ordinary caller ([authorization](callers-and-correlation.md#authentication-is-the-hosts-authorization-is-declared)).

Cache the **filtered** document and its weak `ETag` per approved origin, exact service version and caller authorization context. On the next read, send that same caller's ETag in `If-None-Match`: `304` means retain that caller's cached document, while `200` means replace it. Use `Cache-Control: no-cache` to force revalidation through an intervening browser cache. On sign-in, sign-out, role/token change or caller switch, invalidate the caller's catalog and validator; never reuse another person's ETag or document. The response is `Cache-Control: private, no-cache`, and a caller without a stable subject may receive a fresh revision each time. `snapshot.partial` and `diagnostics` mean that a catalog can be incomplete; `?strict` answers `502` *with the document* for a partial view. An unsupported contract pin answers `406` with a Registry error body. The current local and central `GET /registry` endpoints **do not implement `?refresh`**: do not treat that query as a refresh switch; revalidate with the ETag instead ([local listener](../../src/Capabilities/Registry/Kaleido.Registry.Hosting/README.md)).

For a browser on another origin, configure the host's CORS policy for its approved UI origin: permit the request headers it sends (including authorization, the contract pin, `If-None-Match`, `Idempotency-Key` and the process-id header) and expose `ETag`, `Retry-After`, `X-Kaleido-Process-Id` and `Idempotent-Replayed` if the UI reads them. Kaleido does not configure CORS for unrelated host endpoints.

Index `services[]` by `(id.name, id.version)`, `processes[]` by `id`, and their visible `steps[]` by `id`, retaining the published spelling. A process's `entryPoint` identifies a published starting processor; `initialSteps[]` lists **possible** starting step IDs, not choices for an existing process. Each `StepDefinition` describes `inputs[]` (`id`, `displayName`, `description`, `prompt`, `presence`, `schema`, allowed values and constraints), `availability`, `behavior` hints and `bindings[]`. A `valueSource.kind: "lookup"` names a *pinned* service/version, queryable, optional view and result field; use that target's published query binding with the caller's credential, and let the user choose a result. A field's lookup group ties related selections to one result. Clients that evaluate V1 numeric rules in JavaScript must parse large numbers without losing precision ([V1 values](../registry/v1/README.md#values-and-validation)).

## 2. Run the process, then follow its actual next step

For a new journey, show the caller-visible `initialSteps[]` of the selected process. In PriorAuth Intake, for example, `ValidateMemberStep` can start an intake: the member lookup describes how to find the selected member and enrollment before building its form. Use the **step's published** binding with `operation: "execute"` (currently a per-step `POST /processes/steps/{step}`), and send a JSON body shaped like `{"processStep": { ...the step's input fields... }}`. Omit `X-Kaleido-Process-Id` to start; on continuation, send the returned `processId` in that header. Each logical POST gets a fresh `Idempotency-Key` (below). The generic `POST /processes/execute` binding instead accepts `{"steps":[{"stepName":"...","request":{...}}]}` for a batch. Follow the method and path in the chosen binding rather than constructing either route yourself ([HTTP operations](../../src/Capabilities/Process/Kaleido.Process.Hosting/README.md#http-operations)).

An illustrative PriorAuth Intake request body for `ValidateMemberStep` is:

```json
{
  "processStep": {
    "memberId": "<selected member UUID>",
    "memberEnrollmentId": "<enrollment UUID from the same lookup result>",
    "dateOfService": "<ISO date>"
  }
}
```

Those placeholders are not real patient data or an executable request. The service validates the actual selected values and makes the business decision. If its handler requires `CaptureMemberStep` next, the HTTP `ProcessResult` contains `requiredStep: "CaptureMemberStep"` and a `processId`; it does **not** repeat that step's execute URL or metadata. Look up `CaptureMemberStep` under the same service and pinned version in the Registry, render its `inputs[]`, and continue under the same process id. If there is no `requiredStep`, offer only the names in `availableSteps[]` that the UI supports; they are process-specific, unlike `initialSteps`. If neither is present, inspect `state`, `notice` and the submitted `steps[]` instead of inventing a next step. A successful HTTP status does not mean every submitted step completed: check each `steps[].executionStatus`, `steps[].response` and `steps[].businessMessages`. Framework diagnostics may be absent unless the host opted in.

To resume an existing process, use the published process-level `state` GET binding with its `processId` and exact owner version. The `ProcessStateSnapshot` reports caller-filtered `requiredStep`, `requiredInformationRequest`, `availableSteps` and never-run `steps[]`; attempted step history remains visible even if the caller may no longer run it. A 404 means there is no process at that owner/version. A process ID is not itself an access grant ([caller rules](callers-and-correlation.md)).

## 3. Render questions from the response, not the static step schema

An ordinary step can return `requiredStep` naming an information-answer step and a top-level `requiredInformationRequest`. That request carries the service's **verbatim** title, question text, types, options, `proposedAnswers`, `enableWhen` conditions and `enableBehavior`. Render it without replacing the service's questions with client business rules. Show enabled questions in order; collect the applicable answers and do not submit answers to disabled questions. The PriorAuth UI's InformationRequestForm and InformationStep illustrate this separation, including a new form round when the pending request changes ([information requests](information-requests.md#conditional-questions)).

Post the information step's published execute binding with the same process id and a **new key for this answer submission**. Its `processStep` payload echoes both the pending `informationRequestId` and **this round's `exchangeId`**, plus `items: [{ "itemId": "...", "answers": [{ "value": "..." }] }]`. Do not synthesize or reuse an exchange id from an older round, even if the questions look identical: stale responses are refused with `pro_information_response_stale` before the handler runs. The current V1 `ProcessResult`/`ProcessStateSnapshot` carry `requiredStep` as a **string** and `requiredInformationRequest` beside it, not the older sample UI's `requiredStep.informationRequest` object ([round trip](information-requests.md#the-round-trip)).

## 4. Give one logical POST one idempotency key

Generate a cryptographically random `Idempotency-Key` for each *new* step submission (for example, `crypto.randomUUID()` in a secure browser context). Retain that key, approved origin and route, process id, caller identity and identical raw JSON body for retries of **that same logical call**, including a double-submit while it is in flight. A refreshed credential may replace an expiring token, but it must still represent the same caller. Do not generate a new key on a network retry, and never reuse a key for different answers or a new step. The PriorAuth UI's IdempotentExecuteService separates the logical call from its bounded transport attempts; a successful replay has `Idempotent-Replayed: true` and must not run the step again ([HTTP idempotency](../../src/Capabilities/Process/Kaleido.Process.Hosting/README.md#optional-keyed-idempotency)).

| Answer | Consumer action |
| --- | --- |
| No response, or a transient transport failure where the answer may have been lost | Retry the **same** call with the **same** key, within a bounded retry policy; do not assume the first attempt did nothing. |
| `409` `pro_idempotency_in_progress` | The first keyed call is still running. Respect `Retry-After` and retry the identical call with that key. |
| `409` `pro_idempotency_outcome_unknown` | The step may have run. **Do not** retry it with a new key automatically; read process state and ask the caller to reconcile. |
| `409` `pro_process_conflict` | Another request changed the process. Reload state, then decide on a new action; this is not an in-progress keyed replay. |
| `422` `pro_idempotency_key_reused` | The key was paired with a *different* request. Stop; fix the caller's key management. A genuinely new call needs a new key. |

A key prevents duplicate Kaleido step execution for its stored scope; it does not make an unrelated external payment, write or message exactly-once. Anonymous keys must be at least 16 characters and all keys at most 200 ([error codes](../ERROR_CODES.md)).

## 5. Notices, refusals and hand-offs

`notice.code: "pro_not_permitted"` is a **notice**, not an HTTP failure: next steps or an input lookup may be hidden from this caller. Do not reveal a hidden step by guessing a path from a relationship, and do not treat an empty `availableSteps[]` as permission to try one. `pro_process_ended` means no step of this owner runs again on this completed, failed or handed-off process; it can appear in a refused step's outcome rather than as a standalone HTTP error. If a `200` result includes a non-completed `steps[].executionStatus`, show the permitted business messages and handle that outcome without claiming success. Authentication challenges and denials (`401`/`403`) belong to the host's auth scheme; do not assume they contain a Kaleido JSON body.

For a Kaleido HTTP error body, read `errors[]` rather than treating status alone as the reason:

```json
{ "errors": [{ "code": "pro_idempotency_in_progress", "message": "..." }] }
```

Malformed JSON and missing required input produce `400` `argument_error` (non-JSON content type: `415`); invalid step input or an unknown step can produce a `400` Process code. `409` and `422` require the distinct actions above. An outcome that may have executed but could not be saved (`503` `pro_outcome_pending_recovery`, or `409`/`500` `pro_outcome_not_saved`) must not be blindly executed again. Host `500` messages are deliberately generic; do not expose a local exception or credential to the UI ([error codes](../ERROR_CODES.md)).

On a hand-off, the first answer already contains the target's next-step **names** and, if needed, its questions. Retain `(processId, targetProcessorName, targetProcessorVersion)` and look up the target's **exact version** in an approved target origin's Registry before invoking its published binding as the actual caller. The target continues under the **same process id**; do not retry the ended step on the origin, guess a target URL, or drift to a new current version after a rollout. A later read of the origin's state does not replay the target's immediate choices; read the pinned target state when fresh choices are needed. The PriorAuth UI's ProcessService and `ProcessStateService` show the separation between navigation, a current process and a target processor; a current V1 consumer must additionally retain the target version and resolve operations from V1 bindings ([hand-offs](processes.md#across-processors)).

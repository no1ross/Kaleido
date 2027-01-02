# 0070. Shared input item types are opt-in Registry hints

- **Status:** Accepted
- **Date:** 2027-01-02
- **Related:** #684, ADR 0002, ADR 0003, ADR 0007, ADR 0057

## Context

A typed Process step publishes its fixed fields through Registry V1; an information request supplies runtime-decided questions and their item types. Agents, IVRs and UIs need to interpret the same kinds of input in either case, without making every step a questionnaire or choosing a particular UI control. Queryable query-context fields and parameters also describe inputs. The information-request enum was owned by Process, which the shared Registry projector and Queryable cannot reference.

## Decision

`InputItemType` and an opt-in `[InputItem]` property attribute are owned by `Kaleido.Registry`, a dependency of both Process and Queryable. The existing `InformationItemType` is moved and renamed without a CLR alias; the information request keeps its JSON enum values and answer semantics. The Registry V1 `ValueDefinition.itemType` is an optional input hint, published only for annotated Process step properties, Queryable query-context fields and source/view parameters. `ValueSchema` remains the typed-value rule. Result properties do not receive the hint, even when a Queryable source returns the same CLR context record.

An annotated `Choice` requires an existing Process lookup on that property. Queryable publishes no lookup in this slice and thus cannot annotate a `Choice`; runtime information requests continue to offer inline options without a lookup. `Group` and `Display` remain valid for questionnaire structure but not typed property inputs. A consumer analyzer reports statically provable invalid uses, and Registry startup validation rejects incompatible V1 definitions independently of the analyzer. The hint selects no record, grants no access and mandates no UI widget. Caller-filtered views do not retain a `choice` hint when they withhold its lookup source.

## Alternatives considered

- Copy step property declarations into `InformationRequest`: rejected by ADR 0003; prompts are hints, runtime question text is verbatim, and answer protocols differ.
- Add a second Process-only item enum or put the attribute on `[ProcessStep]`: rejected because it duplicates the shared vocabulary or describes a whole step instead of one field.
- Treat static enum allowed values as a `Choice` lookup or add Queryable lookup now: deferred; a lookup identifies a selectable result source, which enum membership does not.
- Require the annotation on every field: rejected; the existing technical schema remains useful without advanced semantic hints.

## Consequences

The CLR rename is intentionally source-breaking before 1.0; tests pin the unchanged questionnaire wire strings. Registry V1 gains an optional schema property, not another endpoint, execution response, store column or mandatory field. The data-only V1 model marks this one nullable property for JSON null omission so unannotated values do not emit `itemType: null`; serialization logic remains outside Contracts. Consumer analyzers and local/central publication tests must agree with the semantic validator. Future choice-source designs require a separate decision.

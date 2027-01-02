namespace Kaleido.Contracts.Registry.V1;

/// <summary>Describes a named input, query field or technical output without containing its actual value.</summary>
/// <remarks>The same shape can describe a nested object property; its context determines whether the value is accepted as input or expected as output.</remarks>
public sealed record ValueDefinition
{
    /// <summary>The stable identifier within its owning step, queryable, result or object.</summary>
    /// <remarks>Object-property maps use this same identifier as the property's key; a display label never replaces it.</remarks>
    public required string Id { get; init; }

    /// <summary>The optional label shown to a person instead of the machine identifier.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional human-readable meaning of this field or result value.</summary>
    public string? Description { get; init; }

    /// <summary>Optional wording suggested when collecting an input from a person.</summary>
    /// <remarks>A prompt is presentation guidance, not a required question or an accepted value.</remarks>
    public string? Prompt { get; init; }

    /// <summary>Optional questionnaire-style meaning of an input, such as <c>longText</c> or <c>choice</c>.</summary>
    /// <remarks>Only step inputs and Queryable query-context fields or parameters use this hint. It does not change <see cref="Schema"/> or describe an output. Unannotated values omit the member on JSON reads.</remarks>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ItemType { get; init; }

    /// <summary>Separately declares whether this named value must occur and may explicitly be null.</summary>
    /// <remarks>It says nothing about empty strings or other restrictions on non-null values; those belong to <see cref="Schema"/>.</remarks>
    public required PresenceDefinition Presence { get; init; }

    /// <summary>The declared kind, nested shape and non-null value restrictions for this field.</summary>
    /// <remarks>For an input these are accepted-value rules; for a technical result they describe the shape a caller can expect, not the handler's actual result.</remarks>
    public required ValueSchema Schema { get; init; }

    /// <summary>Optional reference to a queryable whose results may supply this input.</summary>
    /// <remarks>It points to possible choices; the caller selects a result, and the Registry does not run the query or pick on the caller's behalf.</remarks>
    public ValueSourceDefinition? ValueSource { get; init; }

    /// <summary>Optional message about this value in the caller-visible Registry view.</summary>
    /// <remarks>For example, a lookup may be withheld from this caller while the input remains visible; the notice does not grant access or change the value rules.</remarks>
    public NoticeDefinition? Notice { get; init; }

    /// <summary>Filter, free-text search and sort operations supported when this is a query field.</summary>
    /// <remarks>Absence on an input, parameter or output does not describe queryability; an absent operation on a query field is not advertised.</remarks>
    public FieldCapabilities? Capabilities { get; init; }

    /// <summary>Declared sensitivity labels for this value; empty when none were published.</summary>
    /// <remarks>A label informs consumers about handling sensitive data; it is neither an authorization decision nor proof that an unlabelled value is safe.</remarks>
    public IReadOnlyList<ClassificationDefinition> Classifications { get; init; } = [];
}

/// <summary>Separates whether a named value must occur from whether it may explicitly be null.</summary>
/// <remarks>Optional non-nullable, optional nullable, required non-nullable and required nullable are four distinct declarations; empty strings are governed separately by value constraints.</remarks>
public sealed record PresenceDefinition
{
    /// <summary>Whether the containing input or result must include this named value.</summary>
    /// <remarks>When false the value may be omitted; when true it must occur even if <see cref="Nullable"/> allows null.</remarks>
    public required bool Required { get; init; }

    /// <summary>Whether a supplied value may be null.</summary>
    /// <remarks>When false null is not accepted even if omission is permitted; it does not prohibit empty strings or empty arrays.</remarks>
    public required bool Nullable { get; init; }
}

/// <summary>Describes the kind and possible contents of one value.</summary>
/// <remarks>Nested arrays, structured objects and string-keyed maps use further schemas. Only restrictions applicable to <see cref="Type"/> have meaning; an absent restriction makes no claim.</remarks>
public sealed record ValueSchema
{
    /// <summary>The value kind: <see langword="string"/>, <c>boolean</c>, <c>integer</c>, <c>number</c>, <c>array</c>, <see langword="object"/> or <c>binary</c>.</summary>
    /// <remarks><c>integer</c> has no fractional part; <c>number</c> may. An object may have named fields or be a map with string keys. Binary means bytes; a transport chooses their encoding.</remarks>
    public required string Type { get; init; }

    /// <summary>Whether a nested item, map value or query-result element of this kind may be null.</summary>
    /// <remarks>A named field instead declares its nullability in <see cref="PresenceDefinition.Nullable"/>. Omission is a different question.</remarks>
    public bool? Nullable { get; init; }

    /// <summary>An optional semantic refinement of <see cref="Type"/>, such as a UUID, date or decimal number.</summary>
    /// <remarks>It helps a consumer interpret the value; it is not enum membership and does not by itself assert a separate validation rule.</remarks>
    public string? Format { get; init; }

    /// <summary>The inclusive minimum number of Unicode characters in a non-null string.</summary>
    /// <remarks><c>1</c> rules out the empty string, not a string consisting only of whitespace.</remarks>
    public int? MinLength { get; init; }

    /// <summary>The inclusive maximum number of Unicode characters in a non-null string.</summary>
    /// <remarks>Length does not mean bytes, visual width or an implementation's character-storage units.</remarks>
    public int? MaxLength { get; init; }

    /// <summary>An optional portable text pattern limiting non-null string values.</summary>
    /// <remarks>The V1 pattern dialect is specified outside this data model; matching is not implicitly anchored to the entire string.</remarks>
    public string? Pattern { get; init; }

    /// <summary>An inclusive lower bound: the numeric value must be greater than or equal to it.</summary>
    public decimal? Minimum { get; init; }

    /// <summary>An inclusive upper bound: the numeric value must be less than or equal to it.</summary>
    public decimal? Maximum { get; init; }

    /// <summary>An exclusive lower bound: the numeric value must be strictly greater than it.</summary>
    public decimal? ExclusiveMinimum { get; init; }

    /// <summary>An exclusive upper bound: the numeric value must be strictly less than it.</summary>
    public decimal? ExclusiveMaximum { get; init; }

    /// <summary>The inclusive minimum count of elements in a non-null array.</summary>
    public int? MinItems { get; init; }

    /// <summary>The inclusive maximum count of elements in a non-null array.</summary>
    public int? MaxItems { get; init; }

    /// <summary>The kind and restrictions that apply to each element of an array.</summary>
    /// <remarks>An array needs an item schema; its <see cref="ValueSchema.Nullable"/> describes whether each element may itself be null, separately from the array's nullability.</remarks>
    public ValueSchema? Items { get; init; }

    /// <summary>Known named values of a structured object, keyed by their stable property IDs.</summary>
    /// <remarks>Each key must equal the nested <see cref="ValueDefinition.Id"/>. Listing known properties does not prohibit additional fields.</remarks>
    public IReadOnlyDictionary<string, ValueDefinition>? Properties { get; init; }

    /// <summary>The kind and restrictions on values of a map whose keys are arbitrary strings.</summary>
    /// <remarks>This describes map values, including their nested nullability. It is not a rule that rejects unlisted fields of an ordinary structured object.</remarks>
    public ValueSchema? AdditionalProperties { get; init; }

    /// <summary>Exact scalar values that may be supplied when the list is non-empty.</summary>
    /// <remarks>An empty list states no allowed-value restriction. The value carried by each choice—not its label or ID—is the one accepted.</remarks>
    public IReadOnlyList<AllowedValueDefinition> AllowedValues { get; init; } = [];

    /// <summary>Exact scalar values that must not be supplied.</summary>
    /// <remarks>Empty means no values are explicitly denied. A value listed here is denied even if it also appears in <see cref="AllowedValues"/>.</remarks>
    public IReadOnlyList<AllowedValueDefinition> DeniedValues { get; init; } = [];
}

/// <summary>One exact scalar value accepted or denied by a value definition.</summary>
/// <remarks>The value, not its optional ID or presentation text, is what a consumer supplies. Only the member selected by <see cref="Kind"/> is populated.</remarks>
public sealed record AllowedValueDefinition
{
    /// <summary>The value kind: "string", <c>integer</c>, <c>number</c>, <c>boolean</c> or "null".</summary>
    /// <remarks>"null" has no populated value member; integer choices must have no fractional part.</remarks>
    public required string Kind { get; init; }

    /// <summary>The accepted or denied text when <see cref="Kind"/> is "string".</summary>
    public string? StringValue { get; init; }

    /// <summary>The exact accepted or denied numeric value when <see cref="Kind"/> is <c>integer</c> or <c>number</c>.</summary>
    public decimal? NumericValue { get; init; }

    /// <summary>The accepted or denied truth value when <see cref="Kind"/> is <c>boolean</c>.</summary>
    public bool? BooleanValue { get; init; }

    /// <summary>Optional presentation identifier for the choice; never a replacement for its value.</summary>
    public string? Id { get; init; }

    /// <summary>Optional text a person can read instead of the choice's raw value.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional human-readable explanation of the choice.</summary>
    public string? Description { get; init; }
}

/// <summary>Describes how a caller may obtain an input value from a queryable result.</summary>
/// <remarks>This is a reference to a source of possible choices, not a selected value or an instruction to run a query automatically.</remarks>
public sealed record ValueSourceDefinition
{
    /// <summary>The source mechanism; V1 defines only <c>lookup</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>The pinned queryable, result field and grouping information for the lookup.</summary>
    public required LookupSourceDefinition Lookup { get; init; }
}

/// <summary>Identifies a queryable result field that can supply a step input.</summary>
public sealed record LookupSourceDefinition
{
    /// <summary>The exact service and version publishing the queryable.</summary>
    /// <remarks>It does not choose a current or compatible version when one is omitted; the version is required.</remarks>
    public required ServiceReference Service { get; init; }

    /// <summary>The published queryable ID within <see cref="Service"/>.</summary>
    public required string Queryable { get; init; }

    /// <summary>Optional view ID within <see cref="Queryable"/>; absent means a direct source query.</summary>
    public string? View { get; init; }

    /// <summary>The ID of the field taken from one selected result to fill the input.</summary>
    public required string ValueField { get; init; }

    /// <summary>IDs of result fields shown to a person to distinguish choices, in display order.</summary>
    /// <remarks>These fields help identify a result; they are not automatically submitted as other inputs.</remarks>
    public IReadOnlyList<string> DisplayFields { get; init; } = [];

    /// <summary>Identifies inputs of the same step whose values must come from one chosen result.</summary>
    /// <remarks>Equal group IDs link inputs to one result; different groups may be selected independently.</remarks>
    public required string Group { get; init; }
}

/// <summary>Non-error information about a value in the Registry view visible to a caller.</summary>
public sealed record NoticeDefinition
{
    /// <summary>A stable code a consumer can recognize without parsing <see cref="Message"/>.</summary>
    public required string Code { get; init; }

    /// <summary>Explanation intended for the caller, such as why a lookup cannot be shown.</summary>
    public required string Message { get; init; }
}

/// <summary>A declared data-sensitivity label on a field or result value.</summary>
public sealed record ClassificationDefinition
{
    /// <summary>The taxonomy or vocabulary in which <see cref="Code"/> is defined.</summary>
    public required string Namespace { get; init; }

    /// <summary>The classification value within <see cref="Namespace"/>, such as <c>PHI</c>.</summary>
    /// <remarks>This label guides sensitive-data handling; it does not authorize a caller or enforce redaction on its own.</remarks>
    public required string Code { get; init; }
}

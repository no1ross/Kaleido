namespace Kaleido.Contracts.Registry.V1;

/// <summary>Published guidance about who may use a capability, not a grant of access.</summary>
/// <remarks>The destination decides authorization on every call; a consumer must not infer permission from this description alone.</remarks>
public sealed record AccessDefinition
{
    /// <summary>The declared access state: <c>unspecified</c>, <c>anonymous</c>, <c>authenticated</c> or <c>restricted</c>.</summary>
    /// <remarks><c>unspecified</c> has no explicit capability rule and leaves interpretation to the service's mode; it does not mean public. <c>anonymous</c> explicitly allows unauthenticated callers, <c>authenticated</c> requires a known caller, and <c>restricted</c> names further requirements.</remarks>
    public required string Mode { get; init; }

    /// <summary>Additional requirements a restricted caller must meet together.</summary>
    /// <remarks>Every entry must be satisfied (AND); <see cref="AccessRequirement.Match"/> controls how values within one entry combine. Empty means no further requirements are declared.</remarks>
    public IReadOnlyList<AccessRequirement> Requirements { get; init; } = [];
}

/// <summary>One declared role test or a named policy controlled by the publishing service.</summary>
public sealed record AccessRequirement
{
    /// <summary>Requirement kind: <c>role</c> or <c>policy-reference</c> in V1.</summary>
    /// <remarks>A policy reference is opaque to a generic consumer; it does not define how the service evaluates that policy.</remarks>
    public required string Type { get; init; }

    /// <summary>The producer-defined vocabulary for an opaque policy reference.</summary>
    /// <remarks>Required for <c>policy-reference</c>; roles are identified by their names without this namespace.</remarks>
    public string? Namespace { get; init; }

    /// <summary>Role names or policy references evaluated according to <see cref="Match"/>.</summary>
    /// <remarks>They are identifiers, not display labels; a role's spelling and case are significant.</remarks>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary><c>any</c> requires one matching value; <c>all</c> requires every value.</summary>
    public required string Match { get; init; }
}

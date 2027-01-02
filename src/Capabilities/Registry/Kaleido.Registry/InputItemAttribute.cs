namespace Kaleido.Registry;

/// <summary>Declares the optional questionnaire-style meaning of an input property.</summary>
/// <param name="type">The meaning of the input, independent of its CLR value type.</param>
/// <remarks>
/// Applies to Process step inputs and Queryable query-context fields or parameters. The property's
/// CLR type and published Registry V1 schema remain the authority for accepted values. A choice
/// requires an existing Process lookup; this attribute does not supply options or run a lookup.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class InputItemAttribute(InputItemType type) : Attribute
{
    /// <summary>The declared input item type.</summary>
    public InputItemType Type { get; } = type;
}

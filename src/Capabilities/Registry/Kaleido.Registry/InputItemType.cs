namespace Kaleido.Registry;

/// <summary>The semantic kind of an input item, either a runtime question or a declared input property.</summary>
public enum InputItemType
{
    /// <summary>Free text on one line; a runtime question requires a non-empty answer.</summary>
    Text,

    /// <summary>Free text that may span lines; a runtime question requires a non-empty answer.</summary>
    LongText,

    /// <summary>Yes/no; the answer is <see langword="true"/> or <see langword="false"/>.</summary>
    Boolean,

    /// <summary>A whole number, for example <c>42</c>.</summary>
    WholeNumber,

    /// <summary>A number, for example <c>12.5</c> (invariant culture).</summary>
    Number,

    /// <summary>A date, <c>yyyy-MM-dd</c>.</summary>
    Date,

    /// <summary>A date and time in ISO 8601, for example <c>2024-05-01T13:30:00Z</c>.</summary>
    DateTime,

    /// <summary>One offered option in a runtime question, or one selected result from a declared input lookup.</summary>
    Choice,

    /// <summary>Text to show, with no answer.</summary>
    Display,

    /// <summary>A container for nested items, with no answer of its own.</summary>
    Group,
}

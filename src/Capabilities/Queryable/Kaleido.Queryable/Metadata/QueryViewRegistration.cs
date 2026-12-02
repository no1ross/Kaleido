namespace Kaleido.Queryable.Metadata;

/// <summary>A discovered local query view's private CLR execution handles.</summary>
/// <param name="QueryViewType">The view type (the capability's identity).</param>
/// <param name="ViewType">The record type the view returns.</param>
/// <param name="ViewParametersType">The view's parameters record.</param>
/// <param name="SourceType">The local source the view projects.</param>
/// <param name="QueryContextType">The source's query context record.</param>
[ExcludeFromCodeCoverage]
internal sealed record QueryViewRegistration(
    Type QueryViewType,
    Type ViewType,
    Type ViewParametersType,
    Type SourceType,
    Type QueryContextType);

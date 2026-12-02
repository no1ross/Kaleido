namespace Kaleido.Queryable.Metadata;

/// <summary>A discovered query source's private CLR execution handles.</summary>
/// <param name="SourceType">The source type (the capability's identity).</param>
/// <param name="QueryContextType">The source's query context record.</param>
/// <param name="ResultType">
/// The record type a direct query returns: the query context for a local source, or the source's own
/// result record for a delegated source.
/// </param>
/// <param name="ParametersType">The source's parameters record (<see cref="EmptyQueryViewParameters"/> for local sources).</param>
/// <param name="Kind">The private dispatch shape derived from the source interface.</param>
[ExcludeFromCodeCoverage]
internal sealed record QuerySourceRegistration(
    Type SourceType,
    Type QueryContextType,
    Type ResultType,
    Type ParametersType,
    QuerySourceKind Kind);

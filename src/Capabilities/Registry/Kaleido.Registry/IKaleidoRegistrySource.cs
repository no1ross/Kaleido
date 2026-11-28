namespace Kaleido.Registry;

/// <summary>
/// A registry source: the authority's store, a participant's hydrated full central copy (#553),
/// or the local service version's own catalog (#632). It exposes <see cref="KaleidoRegistry"/>
/// and <see cref="KaleidoRegistryAvailability"/>; in-host readers filter the selected view per
/// caller. Central-mode lookups use the full copy, not a per-service fetch.
/// </summary>
internal interface IKaleidoRegistrySource
{
    /// <summary>
    /// The registry. A source that fetches reports a failed read in <see cref="KaleidoRegistry.Errors"/>
    /// and still returns what it could read.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<KaleidoRegistry> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Each service version's availability (current, address, overall status); empty from a source that
    /// knows no versions.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<KaleidoRegistryAvailability> GetAvailabilityAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Drops any copy the source keeps, so the next read is afresh; nothing to do for a source that keeps none.
    /// </summary>
    /// <param name="cancellationToken">Cancels the removals.</param>
    Task RefreshAsync(
        CancellationToken cancellationToken);
}

using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

/// <summary>
/// A V1 Registry source: the authority's store, a participant's hydrated central copy,
/// or the local service's published view. In-host readers filter the selected view per
/// caller. Central-mode lookups use the full copy, not a per-service fetch.
/// </summary>
internal interface IKaleidoRegistrySource
{
    /// <summary>
    /// The versioned Registry document. A source with failed reads reports them in its
    /// diagnostics while returning what it could read.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<RegistryDocument> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Each service version's availability and routing, without instance details; empty from a
    /// source that knows no versions.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<RegistryAvailabilityDocument> GetAvailabilityAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Drops any cached view, so the next read is fresh; nothing to do for a source that keeps none.
    /// </summary>
    /// <param name="cancellationToken">Cancels the refresh.</param>
    Task RefreshAsync(CancellationToken cancellationToken);
}

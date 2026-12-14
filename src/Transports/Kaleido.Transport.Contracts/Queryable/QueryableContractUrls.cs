namespace Kaleido.Transport.Contracts.Queryable;

/// <summary>Builds service-local HTTP paths for a Queryable source or view.</summary>
/// <remarks>Servers publish these paths; outbound clients select the published path from the target's Registry.</remarks>
public static class QueryableContractUrls
{
    internal const string QueryablePrefix = "/queryable";

    /// <summary>Builds the local query path for a source's direct query.</summary>
    /// <param name="sourceName">The source's chosen route segment, normally its lowercase type name.</param>
    /// <returns>The relative source query path ending in <c>/query</c>.</returns>
    public static string QuerySourceQuery(string sourceName) =>
        $"{QueryablePrefix}/{sourceName}/query";

    /// <summary>Builds the local query path for a view of a source.</summary>
    /// <param name="sourceName">The source's chosen route segment, normally its lowercase type name.</param>
    /// <param name="viewName">The view's chosen route segment, normally its lowercase type name.</param>
    /// <returns>The relative source/view query path ending in <c>/query</c>.</returns>
    public static string QueryViewQuery(string sourceName, string viewName) =>
        $"{QueryablePrefix}/{sourceName}/{viewName}/query";

}

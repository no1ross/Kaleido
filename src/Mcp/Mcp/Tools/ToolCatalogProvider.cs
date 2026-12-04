using Kaleido.Mcp.Observability;
using Microsoft.Extensions.Logging;

namespace Kaleido.Mcp.Tools;

/// <summary>
/// Gives the authenticated inbound caller tools from the central Registry's caller-filtered read,
/// translated into MCP tools. The participant's full hydrated copy is used only for stable names.
/// </summary>
/// <remarks>
/// Nothing is cached per caller. The translation is reused per registry revision: the revision
/// hashes the caller-filtered registry, so the same revision always yields the same tools. Tool
/// names come from the hydrated full registry (<see cref="IKaleidoRegistrySource"/>), so what a
/// caller may see never changes a name (#435); its revision is part of the key too. The translations
/// are kept by this host's MCP registration (<see cref="IToolCatalogCache"/>, #464), whose settings are
/// fixed; without both revisions the provider fails closed rather than caching unknown content.
/// </remarks>
internal interface IToolCatalogProvider
{
    Task<ToolCatalog> GetAsync(CancellationToken cancellationToken);
}

internal sealed partial class ToolCatalogProvider(
    IKaleidoRegistryClient registry,
    IKaleidoRegistrySource unfilteredRegistry,
    IKaleidoInboundCallerAccessor caller,
    IToolCatalogBuilder catalogBuilder,
    IToolCatalogCache catalogs,
    IMcpObservability observability,
    ILogger<ToolCatalogProvider> logger)
    : IToolCatalogProvider
{
    public async Task<ToolCatalog> GetAsync(CancellationToken cancellationToken)
    {
        if (!caller.IsInboundRequest || caller.Principal?.Identity?.IsAuthenticated != true)
        {
            return ToolCatalog.Empty;
        }

        var document = await registry.GetRegistryAsync(etag: null, cancellationToken);
        var response = document.Value ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.EmptyResponse,
            "The central Registry returned no caller-visible capability document.");
        var nameScope = await unfilteredRegistry.GetAsync(cancellationToken);
        var revision = response.Snapshot.Revision;
        var nameRevision = nameScope.Snapshot.Revision;

        // Without both revisions, translate the view but do not cache it.
        var key = !string.IsNullOrWhiteSpace(revision) && !string.IsNullOrWhiteSpace(nameRevision)
            ? $"{revision.Length}:{revision}{nameRevision.Length}:{nameRevision}"
            : null;

        if (key is not null && catalogs.TryGet(key, out var known))
        {
            observability.RegistryRead(McpTelemetry.RegistryHit, revision);

            return known;
        }

        var catalog = catalogBuilder.Build(response, nameScope);

        if (key is not null)
        {
            catalogs.Add(key, catalog);
        }

        observability.RegistryRead(McpTelemetry.RegistryFetched, revision ?? string.Empty);
        Report(catalog);

        return catalog;
    }

    // What an owner should fix for better agent behaviour, once per registry revision.
    private void Report(ToolCatalog catalog)
    {
        if (catalog.MissingDescriptions.Count > 0)
        {
            LogMissingDescriptions(logger, catalog.MissingDescriptions.Count, string.Join(", ", catalog.MissingDescriptions));
        }

        if (catalog.TruncatedNames.Count > 0)
        {
            LogTruncatedNames(logger, catalog.TruncatedNames.Count, string.Join(", ", catalog.TruncatedNames));
        }

        if (catalog.NameCollisions.Count > 0)
        {
            LogNameCollisions(logger, catalog.NameCollisions.Count, string.Join(", ", catalog.NameCollisions));
        }

        if (catalog.UnresolvedLookups.Count > 0)
        {
            LogUnresolvedLookups(logger, catalog.UnresolvedLookups.Count, string.Join(", ", catalog.UnresolvedLookups));
        }

        if (catalog.UnknownListedTools.Count > 0)
        {
            LogUnknownListedTools(logger, catalog.UnknownListedTools.Count, string.Join(", ", catalog.UnknownListedTools));
        }

        if (catalog.IsPartial)
        {
            LogPartialRegistry(logger, string.Join(", ", catalog.UnavailableServices));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido MCP: {Count} name(s) in Kaleido:Mcp:ListedTools are not tools of this caller, so they are not listed (check the names, or the caller's access): {Names}.")]
    private static partial void LogUnknownListedTools(ILogger logger, int count, string names);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido MCP: {Count} tool(s) or argument(s) have no description, so agents must guess what they mean. Add [Description] to: {Missing}.")]
    private static partial void LogMissingDescriptions(ILogger logger, int count, string missing);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido MCP: {Count} tool name(s) exceeded MCP's 64-character limit and were shortened; rename the capability types (KAL2016): {Names}.")]
    private static partial void LogTruncatedNames(ILogger logger, int count, string names);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido MCP: {Count} capability name(s) collide, so their tools carry a suffix derived from each capability; rename the capability types so each name says what it is: {Collisions}.")]
    private static partial void LogNameCollisions(ILogger logger, int count, string collisions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido MCP: {Count} step input lookup(s) name a query that is not published or not visible to this caller, so agents must ask for the value: {Lookups}.")]
    private static partial void LogUnresolvedLookups(ILogger logger, int count, string lookups);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido MCP: the registry is partial; tools from {Services} are missing until those services respond.")]
    private static partial void LogPartialRegistry(ILogger logger, string services);
}

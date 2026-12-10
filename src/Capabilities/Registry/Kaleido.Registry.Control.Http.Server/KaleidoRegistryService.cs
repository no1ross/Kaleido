using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.Control.Http.Server;

/// <summary>The central Registry view visible to the current caller, read from the hydrated authority snapshot.</summary>
public interface IKaleidoRegistryService
{
    /// <summary>Returns the current caller's filtered V1 Registry with a caller-scoped revision.</summary>
    /// <param name="refresh">Refresh the central source before reading it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<RegistryDocument> GetForCallerAsync(bool refresh, CancellationToken cancellationToken);
}

/// <summary>The full central view for trusted in-host consumers; never returned as a caller view.</summary>
internal interface IKaleidoUnfilteredRegistry
{
    Task<RegistryDocument> GetUnfilteredAsync(CancellationToken cancellationToken);
}

internal sealed partial class KaleidoRegistryService(
    IKaleidoRegistrySource source,
    IKaleidoAuthorizer authorizer,
    IHttpContextAccessor httpContextAccessor,
    ILogger<KaleidoRegistryService> logger)
    : IKaleidoRegistryService, IKaleidoUnfilteredRegistry, IRegistryCallerAccessEvaluator
{
    public bool IsEnforced => authorizer.IsEnforced;

    public Task<bool> CanAccessAsync(AuthorizationMetadata? access, ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        authorizer.CanAccessAsync(access, cancellationToken);

    public Task<RegistryDocument> GetUnfilteredAsync(CancellationToken cancellationToken) =>
        SnapshotAsync(source, refresh: false, cancellationToken);

    public Task<RegistryDocument> GetForCallerAsync(bool refresh, CancellationToken cancellationToken) =>
        GetForCallerAsync(source, refresh, cancellationToken);

    internal async Task<RegistryDocument> GetForCallerAsync(
        IKaleidoRegistrySource selected, bool refresh, CancellationToken cancellationToken)
    {
        var response = await SnapshotAsync(selected, refresh, cancellationToken);
        if (!authorizer.IsEnforced)
        {
            return response;
        }

        httpContextAccessor.HttpContext?.InitializeKaleidoCaller();
        return await IRegistryCallerAccessEvaluator.CreateView().ForCallerAsync(response,
            httpContextAccessor.HttpContext?.User ?? new ClaimsPrincipal(), this, local: false,
            (step, input, lookup) => LogLookupNotPermitted(logger, step.Id, input.Id, lookup.Service.Name, lookup.Queryable, lookup.View),
            cancellationToken);
    }

    private async Task<RegistryDocument> SnapshotAsync(IKaleidoRegistrySource selected, bool refresh, CancellationToken cancellationToken)
    {
        if (refresh)
        {
            await selected.RefreshAsync(cancellationToken);
            LogRegistryRebuilt(logger);
        }

        var full = await selected.GetAsync(cancellationToken);
        EnsureOneEntryProcessor(full.Services);
        var result = full with
        {
            Snapshot = full.Snapshot with
            {
                Partial = full.Diagnostics.Errors.Count > 0 || full.Diagnostics.MissingServices.Count > 0,
            },
        };
        if (result.Snapshot.Partial)
        {
            LogRegistryPartial(logger, result.Diagnostics.Errors.Count + result.Diagnostics.MissingServices.Count,
                string.Join(", ", result.Diagnostics.Errors.Select(e => e.Source).Concat(result.Diagnostics.MissingServices.Select(m => m.Service.Name))));
        }
        else if (logger.IsEnabled(LogLevel.Debug))
        {
            var processCount = result.Services.Sum(service => service.Processes.Count);
            var queryableCount = result.Services.Sum(service => service.Queryables.Count);
            LogRegistryBuilt(logger, processCount, queryableCount);
        }

        return result;
    }

    private static void EnsureOneEntryProcessor(IReadOnlyList<ServiceDefinition> services)
    {
        var entryProcessors = services.SelectMany(service => service.Processes
                .Where(process => process.EntryPoint).Select(process => $"{service.Id.Name}/{process.Id}"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (entryProcessors.Length > 1)
        {
            throw new KaleidoConfigurationException(RegistryErrorCodes.InvalidRegistration,
                $"Multiple processors are marked as entry processors: {string.Join(", ", entryProcessors)}. " +
                "Only one processor in a distributed system should have EntryPoint set to true.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Step {StepName} input {FieldName} looks up {Service}/{Source}/{View}, which the caller may not use (or which is not published to this host); the lookup is left out (pro_not_permitted). Check the caller's roles, and that the hosts share policy names.")]
    private static partial void LogLookupNotPermitted(ILogger logger, string stepName, string fieldName, string service, string source, string? view);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Registry rebuilt via force refresh.")]
    private static partial void LogRegistryRebuilt(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Registry response is partial — {ErrorCount} downstream client(s) failed or expected service(s) are missing: {ClientNames}.")]
    private static partial void LogRegistryPartial(ILogger logger, int errorCount, string clientNames);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Registry response built: {ProcessCount} process(es), {QueryableCount} queryable(s).")]
    private static partial void LogRegistryBuilt(ILogger logger, int processCount, int queryableCount);
}

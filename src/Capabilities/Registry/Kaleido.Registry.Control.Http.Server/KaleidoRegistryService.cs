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
    : IKaleidoRegistryService, IKaleidoUnfilteredRegistry
{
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
        var filtered = await FilterForCallerAsync(response, cancellationToken);
        return filtered with { Snapshot = filtered.Snapshot with { Revision = ComputeRevision(filtered) } };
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

    private async Task<RegistryDocument> FilterForCallerAsync(RegistryDocument response, CancellationToken cancellationToken)
    {
        var lookups = new LookupSources(response.Services);
        var visible = new List<ServiceDefinition>();
        foreach (var service in response.Services)
        {
            var processes = await FilterProcessesAsync(service, lookups, cancellationToken);
            var queryables = await FilterQueryablesAsync(service, cancellationToken);
            if (processes.Count > 0 || queryables.Count > 0)
            {
                visible.Add(service with { Processes = processes, Queryables = queryables });
            }
        }

        return response with
        {
            Services = visible,
            Routing = [.. response.Routing.Where(route => visible.Exists(service =>
                string.Equals(route.Service.Name, service.Id.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(route.Service.Version, service.Id.Version, StringComparison.Ordinal)))],
        };
    }

    private async Task<IReadOnlyList<ProcessDefinition>> FilterProcessesAsync(
        ServiceDefinition service, LookupSources lookups, CancellationToken cancellationToken)
    {
        var visible = new List<ProcessDefinition>();
        foreach (var process in service.Processes)
        {
            var steps = new List<StepDefinition>();
            foreach (var step in process.Steps)
            {
                if (!await CanAccessAsync(step.Access, service.Id.Name, cancellationToken))
                {
                    continue;
                }

                steps.Add(step);
            }

            if (process.Steps.Count > 0 && steps.Count == 0)
            {
                continue;
            }

            var ids = steps.Select(step => step.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var described = new List<StepDefinition>(steps.Count);
            foreach (var step in steps)
            {
                var inputs = new List<ValueDefinition>(step.Inputs.Count);
                foreach (var input in step.Inputs)
                {
                    var lookup = input.ValueSource?.Lookup;
                    inputs.Add(lookup is not null && !await CanUseAsync(lookup, lookups, cancellationToken)
                        ? NotPermittedLookup(step, input, lookup)
                        : input);
                }

                described.Add(step with
                {
                    Availability = step.Availability with
                    {
                        DependsOn = [.. step.Availability.DependsOn.Where(ids.Contains)],
                        AvailableAfter = [.. step.Availability.AvailableAfter.Where(ids.Contains)],
                        AvailableUntil = [.. step.Availability.AvailableUntil.Where(ids.Contains)],
                    },
                    Inputs = inputs,
                });
            }

            visible.Add(process with
            {
                InitialSteps = [.. process.InitialSteps.Where(ids.Contains)],
                Steps = described,
            });
        }

        return visible;
    }

    private static readonly NoticeDefinition LookupNotPermitted = new()
    {
        Code = "pro_not_permitted",
        Message = "You do not have access to the query that fills this input.",
    };

    private ValueDefinition NotPermittedLookup(StepDefinition step, ValueDefinition input, LookupSourceDefinition lookup)
    {
        LogLookupNotPermitted(logger, step.Id, input.Id, lookup.Service.Name, lookup.Queryable, lookup.View);
        return input with { ValueSource = null, Notice = LookupNotPermitted };
    }

    private async Task<bool> CanUseAsync(LookupSourceDefinition lookup, LookupSources lookups, CancellationToken cancellationToken)
    {
        var found = await lookups.FindAsync(lookup, cancellationToken);
        if (found is not { } queryable)
        {
            return false;
        }

        if (lookup.View is not { } viewName)
        {
            return await CanAccessAsync(queryable.Queryable.Access, queryable.Service.Name, cancellationToken);
        }

        var view = queryable.Queryable.Views.FirstOrDefault(x => string.Equals(x.Id, viewName, StringComparison.OrdinalIgnoreCase));
        return view is not null && await CanAccessAsync(view.Access, queryable.Service.Name, cancellationToken);
    }

    private async Task<IReadOnlyList<QueryableDefinition>> FilterQueryablesAsync(ServiceDefinition service, CancellationToken cancellationToken)
    {
        var visible = new List<QueryableDefinition>();
        foreach (var queryable in service.Queryables)
        {
            var allowed = await CanAccessAsync(queryable.Access, service.Id.Name, cancellationToken);
            var views = new List<QueryableViewDefinition>();
            foreach (var view in queryable.Views)
            {
                if (!await CanAccessAsync(view.Access, service.Id.Name, cancellationToken))
                {
                    continue;
                }

                views.Add(view);
            }

            if (allowed || views.Count > 0)
            {
                visible.Add(queryable with { Bindings = allowed ? queryable.Bindings : [], Views = views });
            }
        }

        return visible;
    }

    // V1 access is guidance; translate only the subset the host authorizer can evaluate exactly.
    // Unknown modes, extra requirements and unrepresentable conjunctions must not grant discovery.
    private async Task<bool> CanAccessAsync(AccessDefinition? access, string serviceName, CancellationToken cancellationToken)
    {
        if (access is null || access.Mode is "unspecified")
        {
            return access?.Requirements.Count is not > 0 &&
                await authorizer.CanAccessAsync(AuthorizationMetadata.Unspecified, cancellationToken);
        }

        if (access.Mode is "anonymous")
        {
            return access.Requirements.Count == 0 && await authorizer.CanAccessAsync(
                new AuthorizationMetadata(Policy: null, Roles: []) { AllowAnonymous = true }, cancellationToken);
        }

        if (access.Mode is "authenticated")
        {
            return access.Requirements.Count == 0 && httpContextAccessor.HttpContext?.User.Identity?.IsAuthenticated == true;
        }

        if (access.Mode is not "restricted" || access.Requirements.Any(r => r.Type is not ("role" or "policy-reference")))
        {
            return false;
        }

        var roles = access.Requirements.Where(r => r.Type is "role").ToArray();
        var policies = access.Requirements.Where(r => r.Type is "policy-reference").ToArray();
        if (access.Requirements.Count == 0 || roles.Length > 1 || policies.Length > 1 ||
            roles.Any(r => r.Namespace is not null || r.Values.Count == 0 ||
                (r.Match is not "any" && (r.Match is not "all" || r.Values.Count != 1))) ||
            policies.Any(p => p.Match is not "all" || p.Values.Count != 1 ||
                !string.Equals(p.Namespace, serviceName, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return await authorizer.CanAccessAsync(new AuthorizationMetadata(
            policies.FirstOrDefault()?.Values[0], roles.FirstOrDefault()?.Values ?? []), cancellationToken);
    }

    private string ComputeRevision(RegistryDocument response)
    {
        var caller = httpContextAccessor.HttpContext?.User is { Identity.IsAuthenticated: true } user
            ? (user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier)) is { Value.Length: > 0 } subject
                ? $"{subject.Issuer}\u001f{subject.Value}"
                : Guid.NewGuid().ToString("N")
            : null;
        var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { Caller = caller, Registry = response with { Snapshot = response.Snapshot with { Revision = null, GeneratedAt = default } } },
            KaleidoJsonOptions.Options);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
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

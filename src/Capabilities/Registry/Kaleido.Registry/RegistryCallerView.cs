using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal sealed class RegistryCallerView
{
    private readonly NoticeDefinition _lookupNotPermitted = new()
    {
        Code = "pro_not_permitted",
        Message = "You do not have access to the query that fills this input.",
    };

    public Task<RegistryDocument> ForCallerAsync(RegistryDocument full, ClaimsPrincipal caller,
        IRegistryCallerAccessEvaluator evaluator, bool local, CancellationToken cancellationToken) =>
        ForCallerAsync(full, caller, evaluator, local, onDeniedLookup: null, cancellationToken);

    public async Task<RegistryDocument> ForCallerAsync(RegistryDocument full, ClaimsPrincipal caller,
        IRegistryCallerAccessEvaluator evaluator, bool local,
        Action<StepDefinition, ValueDefinition, LookupSourceDefinition>? onDeniedLookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(evaluator);
        cancellationToken.ThrowIfCancellationRequested();
        if (!evaluator.IsEnforced)
        {
            return full;
        }

        var visible = new List<ServiceDefinition>();
        foreach (var service in full.Services)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var queryables = await FilterQueryablesAsync(service, caller, evaluator, cancellationToken);
            var processes = await FilterProcessesAsync(service, full.Services, queryables, caller, evaluator, local, onDeniedLookup, cancellationToken);
            if (processes.Count > 0 || queryables.Count > 0)
            {
                visible.Add(service with { Processes = processes, Queryables = queryables });
            }
        }

        var filtered = full with
        {
            Services = visible,
            Routing = [.. full.Routing.Where(route => visible.Exists(service =>
                string.Equals(route.Service.Name, service.Id.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(route.Service.Version, service.Id.Version, StringComparison.Ordinal)))],
        };
        return filtered with { Snapshot = filtered.Snapshot with { Revision = Revision(filtered, caller) } };
    }

    private static async Task<IReadOnlyList<QueryableDefinition>> FilterQueryablesAsync(ServiceDefinition service,
        ClaimsPrincipal caller, IRegistryCallerAccessEvaluator evaluator, CancellationToken cancellationToken)
    {
        var visible = new List<QueryableDefinition>();
        foreach (var queryable in service.Queryables)
        {
            var allowed = await CanAccessAsync(queryable.Access, service.Id.Name, caller, evaluator, cancellationToken);
            var views = new List<QueryableViewDefinition>();
            foreach (var view in queryable.Views)
            {
                if (await CanAccessAsync(view.Access, service.Id.Name, caller, evaluator, cancellationToken))
                {
                    views.Add(view);
                }
            }

            if (allowed || views.Count > 0)
            {
                visible.Add(queryable with { Bindings = allowed ? queryable.Bindings : [], Views = views });
            }
        }

        return visible;
    }

    private async Task<IReadOnlyList<ProcessDefinition>> FilterProcessesAsync(ServiceDefinition service,
        IReadOnlyList<ServiceDefinition> allServices, IReadOnlyList<QueryableDefinition> queryables,
        ClaimsPrincipal caller, IRegistryCallerAccessEvaluator evaluator, bool local,
        Action<StepDefinition, ValueDefinition, LookupSourceDefinition>? onDeniedLookup, CancellationToken cancellationToken)
    {
        var visible = new List<ProcessDefinition>();
        foreach (var process in service.Processes)
        {
            var steps = new List<StepDefinition>();
            foreach (var step in process.Steps)
            {
                if (await CanAccessAsync(step.Access, service.Id.Name, caller, evaluator, cancellationToken))
                {
                    steps.Add(step);
                }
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
                    if (lookup is not null && !await CanUseAsync(lookup, service, allServices, queryables,
                        caller, evaluator, local, cancellationToken))
                    {
                        onDeniedLookup?.Invoke(step, input, lookup);
                        inputs.Add(input with { ValueSource = null, Notice = _lookupNotPermitted });
                    }
                    else
                    {
                        inputs.Add(input);
                    }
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

            visible.Add(process with { InitialSteps = [.. process.InitialSteps.Where(ids.Contains)], Steps = described });
        }

        return visible;
    }

    private static async Task<bool> CanUseAsync(LookupSourceDefinition lookup, ServiceDefinition publisher,
        IReadOnlyList<ServiceDefinition> allServices, IReadOnlyList<QueryableDefinition> queryables,
        ClaimsPrincipal caller, IRegistryCallerAccessEvaluator evaluator, bool local, CancellationToken cancellationToken)
    {
        var target = local
            ? string.Equals(lookup.Service.Name, publisher.Id.Name, StringComparison.OrdinalIgnoreCase) &&
              string.Equals(lookup.Service.Version, publisher.Id.Version, StringComparison.Ordinal) ? publisher : null
            : allServices.FirstOrDefault(service =>
                string.Equals(service.Id.Name, lookup.Service.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(service.Id.Version, lookup.Service.Version, StringComparison.Ordinal));
        if (target is null)
        {
            return false;
        }

        var queryable = (local ? queryables : target.Queryables).FirstOrDefault(source =>
            string.Equals(source.Id, lookup.Queryable, StringComparison.OrdinalIgnoreCase));
        if (queryable is null)
        {
            return false;
        }

        if (lookup.View is { } viewName)
        {
            var view = queryable.Views.FirstOrDefault(view => string.Equals(view.Id, viewName, StringComparison.OrdinalIgnoreCase));
            return view is not null && (local ||
                await CanAccessAsync(view.Access, target.Id.Name, caller, evaluator, cancellationToken));
        }

        return local ? queryable.Bindings.Count > 0 :
            await CanAccessAsync(queryable.Access, target.Id.Name, caller, evaluator, cancellationToken);
    }

    // V1 access is guidance; translate only the subset the host authorizer can evaluate exactly.
    // Unknown modes, extra requirements and unrepresentable conjunctions must not grant discovery.
    internal static async Task<bool> CanAccessAsync(AccessDefinition? access, string serviceName,
        ClaimsPrincipal caller, IRegistryCallerAccessEvaluator evaluator, CancellationToken cancellationToken)
    {
        if (access is null || access.Mode is "unspecified")
        {
            return access?.Requirements.Count is not > 0 &&
                await evaluator.CanAccessAsync(AuthorizationMetadata.Unspecified, caller, cancellationToken);
        }

        if (access.Mode is "anonymous")
        {
            return access.Requirements.Count == 0 && await evaluator.CanAccessAsync(
                new AuthorizationMetadata(Policy: null, Roles: []) { AllowAnonymous = true }, caller, cancellationToken);
        }

        if (access.Mode is "authenticated")
        {
            return access.Requirements.Count == 0 && caller.Identity?.IsAuthenticated == true;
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

        return await evaluator.CanAccessAsync(new AuthorizationMetadata(
            policies.FirstOrDefault()?.Values[0], roles.FirstOrDefault()?.Values ?? []), caller, cancellationToken);
    }

    private static string Revision(RegistryDocument document, ClaimsPrincipal caller)
    {
        var identity = caller.Identity?.IsAuthenticated == true
            ? (caller.FindFirst("sub") ?? caller.FindFirst(ClaimTypes.NameIdentifier)) is { Value.Length: > 0 } subject
                ? $"{subject.Issuer}\u001f{subject.Value}"
                : Guid.NewGuid().ToString("N")
            : null;
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Caller = identity,
            Registry = document with { Snapshot = document.Snapshot with { GeneratedAt = default, Revision = null } },
        }, JsonSerializerOptions.Web);
        return Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    }
}

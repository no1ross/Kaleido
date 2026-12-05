using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Http;

namespace Kaleido.Registry.Http.Server;

internal sealed class KaleidoLocalRegistrySource(
    IRegistryV1DefinitionSource definitions,
    TimeProvider time)
{
    private readonly Lazy<RegistryDocument> _snapshot = new(() => Build(definitions.Service(), time));

    public Task<RegistryDocument> GetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_snapshot.Value);
    }

    public async Task<RegistryDocument> GetForCallerAsync(
        IKaleidoAuthorizer authorizer,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var full = await GetAsync(cancellationToken);
        if (!authorizer.IsEnforced)
        {
            return full;
        }

        var visible = new List<ServiceDefinition>();
        foreach (var service in full.Services)
        {
            var queryables = await FilterQueryablesAsync(service.Queryables, service.Id.Name, authorizer, context, cancellationToken);
            var processes = await FilterProcessesAsync(service.Processes, service, queryables, authorizer, context, cancellationToken);
            if (processes.Count > 0 || queryables.Count > 0)
            {
                visible.Add(service with { Processes = processes, Queryables = queryables });
            }
        }

        var keys = visible.Select(service => (service.Id.Name, service.Id.Version)).ToArray();
        var filtered = full with
        {
            Services = visible,
            Routing = [.. full.Routing.Where(route => keys.Any(key =>
                string.Equals(route.Service.Name, key.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(route.Service.Version, key.Version, StringComparison.Ordinal)))],
        };
        return filtered with { Snapshot = filtered.Snapshot with { Revision = Revision(filtered, context.User) } };
    }

    private static async Task<IReadOnlyList<QueryableDefinition>> FilterQueryablesAsync(
        IReadOnlyList<QueryableDefinition> queryables,
        string serviceName,
        IKaleidoAuthorizer authorizer,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var visible = new List<QueryableDefinition>();
        foreach (var queryable in queryables)
        {
            var allowed = await CanAccessAsync(queryable.Access, serviceName, authorizer, context, cancellationToken);
            var views = new List<QueryableViewDefinition>();
            foreach (var view in queryable.Views)
            {
                if (!await CanAccessAsync(view.Access, serviceName, authorizer, context, cancellationToken))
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

    private static async Task<IReadOnlyList<ProcessDefinition>> FilterProcessesAsync(
        IReadOnlyList<ProcessDefinition> processes,
        ServiceDefinition service,
        IReadOnlyList<QueryableDefinition> queryables,
        IKaleidoAuthorizer authorizer,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var visible = new List<ProcessDefinition>();
        foreach (var process in processes)
        {
            var steps = new List<StepDefinition>();
            foreach (var step in process.Steps)
            {
                if (!await CanAccessAsync(step.Access, service.Id.Name, authorizer, context, cancellationToken))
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
            visible.Add(process with
            {
                InitialSteps = [.. process.InitialSteps.Where(ids.Contains)],
                Steps = [.. steps.Select(step => step with
                {
                    Availability = step.Availability with
                    {
                        DependsOn = [.. step.Availability.DependsOn.Where(ids.Contains)],
                        AvailableAfter = [.. step.Availability.AvailableAfter.Where(ids.Contains)],
                        AvailableUntil = [.. step.Availability.AvailableUntil.Where(ids.Contains)],
                    },
                    Inputs = [.. step.Inputs.Select(input => VisibleInput(input, service.Id, queryables))],
                })],
            });
        }

        return visible;
    }

    private static ValueDefinition VisibleInput(
        ValueDefinition input,
        ServiceReference publisher,
        IReadOnlyList<QueryableDefinition> queryables)
    {
        if (input.ValueSource?.Lookup is not { } lookup)
        {
            return input;
        }

        var sameService = string.Equals(lookup.Service.Name, publisher.Name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(lookup.Service.Version, publisher.Version, StringComparison.Ordinal);
        var queryable = sameService ? queryables.FirstOrDefault(source =>
            string.Equals(source.Id, lookup.Queryable, StringComparison.OrdinalIgnoreCase)) : null;
        var permitted = queryable is not null && (lookup.View is { } view
            ? queryable.Views.Any(item => string.Equals(item.Id, view, StringComparison.OrdinalIgnoreCase))
            : queryable.Bindings.Count > 0);
        return permitted ? input : input with
        {
            ValueSource = null,
            Notice = new NoticeDefinition
            {
                Code = "pro_not_permitted",
                Message = "You do not have access to the query that fills this input.",
            },
        };
    }

    private static async Task<bool> CanAccessAsync(
        AccessDefinition? access,
        string serviceName,
        IKaleidoAuthorizer authorizer,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (access?.Mode is "anonymous")
        {
            return await authorizer.CanAccessAsync(new AuthorizationMetadata(Policy: null, Roles: []) { AllowAnonymous = true }, cancellationToken);
        }

        if (access?.Mode is "authenticated")
        {
            return context.User.Identity?.IsAuthenticated == true;
        }

        if (access is null || access.Mode is "unspecified")
        {
            return await authorizer.CanAccessAsync(AuthorizationMetadata.Unspecified, cancellationToken);
        }

        if (access.Mode is not "restricted" || access.Requirements.Any(requirement => requirement.Type is not ("role" or "policy-reference")))
        {
            return false;
        }

        var roles = access.Requirements.Where(requirement => requirement.Type is "role").ToArray();
        var policies = access.Requirements.Where(requirement => requirement.Type is "policy-reference").ToArray();
        if (roles.Length > 1 || policies.Length > 1 ||
            roles.Any(role => role.Match is not "any" && (role.Match is not "all" || role.Values.Count != 1)) ||
            policies.Any(policy => policy.Match is not "all" || policy.Values.Count != 1 ||
                !string.Equals(policy.Namespace, serviceName, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var authorization = new AuthorizationMetadata(
            policies.FirstOrDefault()?.Values[0], roles.FirstOrDefault()?.Values ?? []);
        return await authorizer.CanAccessAsync(authorization, cancellationToken);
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
        }, KaleidoJsonOptions.Options);
        return Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
    }

    private static RegistryDocument Build(ServiceDefinition service, TimeProvider time)
    {
        var hasHttp = service.Processes.Any(process => process.Bindings.Any(IsHttp) ||
                process.Steps.Any(step => step.Bindings.Any(IsHttp))) ||
            service.Queryables.Any(queryable => queryable.Bindings.Any(IsHttp) ||
                queryable.Views.Any(view => view.Bindings.Any(IsHttp)));
        var route = new RouteDefinition
        {
            Service = service.Id,
            Transports = hasHttp ? [new TransportRouteDefinition
            {
                Transport = "http",
                Http = new HttpRouteDefinition { BasePath = "/" },
            }] : [],
        };
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Service = service, Route = route }, KaleidoJsonOptions.Options))).ToLowerInvariant();
        return new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = time.GetUtcNow(), Revision = revision },
            Services = [service],
            Routing = [route],
            Diagnostics = new RegistryDiagnostics(),
        };
    }

    private static bool IsHttp(BindingDefinition binding) =>
        string.Equals(binding.Transport, "http", StringComparison.OrdinalIgnoreCase);
}

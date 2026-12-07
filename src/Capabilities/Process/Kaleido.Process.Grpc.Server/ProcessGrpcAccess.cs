using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Authorization;

namespace Kaleido.Process.Grpc.Server;

internal interface IProcessGrpcAccess
{
    Task AuthorizeStepsAsync(IEnumerable<string> names, ClaimsPrincipal principal, CancellationToken cancellationToken);

    Task AuthorizeStateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken);

    Task<ProcessResult> ForCallerAsync(ProcessResult result, ClaimsPrincipal principal, CancellationToken cancellationToken);

    Task<ProcessStateSnapshot> ForCallerAsync(ProcessStateSnapshot snapshot, ClaimsPrincipal principal, CancellationToken cancellationToken);
}

internal sealed class ProcessGrpcAccess(
    IProcessV1Definitions definitions,
    KaleidoServiceOptions service,
    KaleidoServerOptions server,
    KaleidoProcessGrpcOptions options,
    IAuthorizationService authorization) : IProcessGrpcAccess
{
    private static readonly KaleidoNotice NotPermitted = new(ProcessorErrorCodes.NotPermitted,
        "You do not have access to continue this process.");

    public async Task AuthorizeStepsAsync(IEnumerable<string> names, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var submitted = names.ToArray();
        if (submitted.Length == 0)
        {
            await RequireAsync(access: null, "process execution", principal);
        }

        foreach (var name in submitted)
        {
            await RequireAsync(definitions.Find(name)?.Access, name, principal);
        }
    }

    public Task AuthorizeStateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken) =>
        RequireAsync(access: null, "process state", principal);

    public async Task<ProcessResult> ForCallerAsync(ProcessResult result, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var (required, available, notice) = await VisibleAsync(result.RequiredStep, result.AvailableSteps,
            result.TargetProcessorName, principal);
        return result with
        {
            RequiredStep = required,
            RequiredInformationRequest = required is null ? null : result.RequiredInformationRequest,
            AvailableSteps = available,
            Notice = notice ?? result.Notice,
            Steps = options.IncludeFrameworkMessages ? result.Steps
                : [.. result.Steps.Select(step => step with { RuntimeMessages = [] })],
        };
    }

    public async Task<ProcessStateSnapshot> ForCallerAsync(ProcessStateSnapshot snapshot, ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var (required, available, notice) = await VisibleAsync(snapshot.RequiredStep, snapshot.AvailableSteps,
            snapshot.TargetProcessorName, principal);
        return snapshot with
        {
            RequiredStep = required,
            RequiredInformationRequest = required is null ? null : snapshot.RequiredInformationRequest,
            AvailableSteps = available,
            Notice = notice,
        };
    }

    private async Task<(string? Required, IReadOnlyCollection<string> Available, KaleidoNotice? Notice)> VisibleAsync(
        string? required, IReadOnlyCollection<string> available, string? target, ClaimsPrincipal principal)
    {
        if (server.AuthorizationMode == KaleidoAuthorizationMode.None || target is not null)
        {
            return (required, available, null);
        }

        KaleidoNotice? notice = null;
        if (required is not null && !await AllowedAsync(AuthorizationOf(required), principal))
        {
            required = null;
            notice = NotPermitted;
        }

        var permitted = new List<string>();
        foreach (var name in available)
        {
            if (await AllowedAsync(AuthorizationOf(name), principal))
            {
                permitted.Add(name);
            }
        }

        if (available.Count > 0 && permitted.Count == 0)
        {
            notice = NotPermitted;
        }

        return (required, permitted, notice);
    }

    private AccessDefinition? AuthorizationOf(string name) =>
        (definitions.Find(name) ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Next step '{name}' was not found in this service's Process catalog.")).Access;

    private async Task RequireAsync(AccessDefinition? access, string name, ClaimsPrincipal principal)
    {
        if (!await AllowedAsync(access, principal))
        {
            throw new KaleidoAuthorizationException(name, principal.Identity?.IsAuthenticated == true);
        }
    }

    private async Task<bool> AllowedAsync(AccessDefinition? access, ClaimsPrincipal principal)
    {
        if (server.AuthorizationMode == KaleidoAuthorizationMode.None || access is { Mode: "anonymous", Requirements.Count: 0 })
        {
            return true;
        }

        if (server.AuthorizationMode == KaleidoAuthorizationMode.ZeroTrust
            && access is null or { Mode: "unspecified" })
        {
            return false;
        }

        if (principal.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (access is not { Mode: "restricted" })
        {
            return true;
        }

        foreach (var requirement in access.Requirements)
        {
            if (requirement is { Type: "role", Namespace: null, Match: "any" }
                && requirement.Values.Any(principal.IsInRole))
            {
                continue;
            }

            if (requirement is { Type: "policy-reference", Match: "all" }
                && string.Equals(requirement.Namespace, service.ServiceName, StringComparison.Ordinal)
                && requirement.Values.Count == 1
                && (await authorization.AuthorizeAsync(principal, requirement.Values[0])).Succeeded)
            {
                continue;
            }

            return false;
        }

        return true;
    }
}

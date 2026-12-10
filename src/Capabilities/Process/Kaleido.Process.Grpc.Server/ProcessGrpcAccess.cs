using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc.Server.Authorization;
using Kaleido.Registry;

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
    KaleidoProcessGrpcOptions options,
    IKaleidoGrpcAuthorizer authorization) : IProcessGrpcAccess, IRegistryCallerAccessEvaluator
{
    private static readonly KaleidoNotice NotPermitted = new(ProcessorErrorCodes.NotPermitted,
        "You do not have access to continue this process.");

    public bool IsEnforced => authorization.IsEnforced;

    public Task<bool> CanAccessAsync(AuthorizationMetadata? access, ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        authorization.CanAccessAsync(access, caller, cancellationToken);

    public async Task AuthorizeStepsAsync(IEnumerable<string> names, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var submitted = names.ToArray();
        if (submitted.Length == 0)
        {
            await RequireAsync(access: null, "process execution", principal, cancellationToken);
        }

        foreach (var name in submitted)
        {
            await RequireAsync(definitions.Find(name)?.Access, name, principal, cancellationToken);
        }
    }

    public Task AuthorizeStateAsync(ClaimsPrincipal principal, CancellationToken cancellationToken) =>
        RequireAsync(access: null, "process state", principal, cancellationToken);

    public async Task<ProcessResult> ForCallerAsync(ProcessResult result, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var (required, available, notice) = await VisibleAsync(result.RequiredStep, result.AvailableSteps,
            result.TargetProcessorName, principal, cancellationToken);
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
            snapshot.TargetProcessorName, principal, cancellationToken);
        return snapshot with
        {
            RequiredStep = required,
            RequiredInformationRequest = required is null ? null : snapshot.RequiredInformationRequest,
            AvailableSteps = available,
            Notice = notice,
            Steps = await ProcessStateSnapshot.FilterStepsAsync(snapshot.Steps, definitions.Process(),
                async (step, token) => !authorization.IsEnforced || await AllowedAsync(step.Access, principal, token),
                cancellationToken),
        };
    }

    private async Task<(string? Required, IReadOnlyCollection<string> Available, KaleidoNotice? Notice)> VisibleAsync(
        string? required, IReadOnlyCollection<string> available, string? target, ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (!authorization.IsEnforced || target is not null)
        {
            return (required, available, null);
        }

        KaleidoNotice? notice = null;
        if (required is not null && !await AllowedAsync(AuthorizationOf(required), principal, cancellationToken))
        {
            required = null;
            notice = NotPermitted;
        }

        var permitted = new List<string>();
        foreach (var name in available)
        {
            if (await AllowedAsync(AuthorizationOf(name), principal, cancellationToken))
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

    private async Task RequireAsync(AccessDefinition? access, string name, ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (!await AllowedAsync(access, principal, cancellationToken))
        {
            throw new KaleidoAuthorizationException(name, principal.Identity?.IsAuthenticated == true);
        }
    }

    private Task<bool> AllowedAsync(AccessDefinition? access, ClaimsPrincipal principal, CancellationToken cancellationToken) =>
        RegistryCallerView.CanAccessAsync(access, service.ServiceName, principal, this, cancellationToken);
}

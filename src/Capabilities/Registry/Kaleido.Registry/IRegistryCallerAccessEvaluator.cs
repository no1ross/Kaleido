using System.Security.Claims;

namespace Kaleido.Registry;

internal interface IRegistryCallerAccessEvaluator
{
    static RegistryCallerView CreateView() => new();

    bool IsEnforced { get; }

    Task<bool> CanAccessAsync(AuthorizationMetadata? access, ClaimsPrincipal caller, CancellationToken cancellationToken);
}

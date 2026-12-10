using System.Security.Claims;
using Kaleido.Grpc.Server.Authorization;

namespace Kaleido.Registry.Grpc.Server;

internal sealed class LocalRegistryGrpcAccessEvaluator(IKaleidoGrpcAuthorizer authorization) : IRegistryCallerAccessEvaluator
{
    public bool IsEnforced => authorization.IsEnforced;

    public Task<bool> CanAccessAsync(AuthorizationMetadata? access, ClaimsPrincipal caller, CancellationToken cancellationToken) =>
        authorization.CanAccessAsync(access, caller, cancellationToken);
}

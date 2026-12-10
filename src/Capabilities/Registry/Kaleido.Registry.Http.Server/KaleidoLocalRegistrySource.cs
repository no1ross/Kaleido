using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Http;

namespace Kaleido.Registry.Http.Server;

internal sealed class KaleidoLocalRegistrySource(IKaleidoLocalRegistrySnapshot snapshot)
{
    public Task<RegistryDocument> GetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(snapshot.Document());
    }

    public async Task<RegistryDocument> GetForCallerAsync(
        IKaleidoAuthorizer authorizer,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var full = await GetAsync(cancellationToken);
        return await IRegistryCallerAccessEvaluator.CreateView().ForCallerAsync(full, context.User,
            new HttpCallerAccessEvaluator(authorizer), local: true, cancellationToken);
    }

    private sealed class HttpCallerAccessEvaluator(IKaleidoAuthorizer authorizer) : IRegistryCallerAccessEvaluator
    {
        public bool IsEnforced => authorizer.IsEnforced;

        public Task<bool> CanAccessAsync(AuthorizationMetadata? access, ClaimsPrincipal caller, CancellationToken cancellationToken) =>
            authorizer.CanAccessAsync(access, cancellationToken);
    }
}

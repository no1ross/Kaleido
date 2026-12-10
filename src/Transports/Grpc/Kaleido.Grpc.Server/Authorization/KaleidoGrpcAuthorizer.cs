using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace Kaleido.Grpc.Server.Authorization;

/// <summary>Checks capability declarations against the caller supplied by the gRPC adapter.</summary>
internal interface IKaleidoGrpcAuthorizer
{
    /// <summary>Whether the service enforces capability authorization.</summary>
    bool IsEnforced { get; }

    /// <summary>Evaluates a declaration using the host's ASP.NET authorization policies.</summary>
    Task<bool> CanAccessAsync(
        AuthorizationMetadata? authorization,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken);
}

internal sealed partial class KaleidoGrpcAuthorizer(
    KaleidoServerOptions serviceOptions,
    IAuthorizationService authorizationService,
    IAuthorizationPolicyProvider policyProvider,
    ILogger<KaleidoGrpcAuthorizer> logger)
    : IKaleidoGrpcAuthorizer
{
    private static readonly AuthorizationPolicy Authenticated =
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

    private static readonly ConcurrentDictionary<string, AuthorizationPolicy> RolePolicies = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> UnknownPolicies = new(StringComparer.Ordinal);

    public bool IsEnforced => serviceOptions.AuthorizationMode != KaleidoAuthorizationMode.None;

    public async Task<bool> CanAccessAsync(
        AuthorizationMetadata? authorization,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (!IsEnforced || authorization?.AllowAnonymous == true)
        {
            return true;
        }

        if (authorization?.IsExplicit() != true)
        {
            return serviceOptions.AuthorizationMode != KaleidoAuthorizationMode.ZeroTrust
                && (await authorizationService.AuthorizeAsync(principal, resource: null, Authenticated)).Succeeded;
        }

        if (await PolicyForAsync(authorization) is not { } policy)
        {
            return false;
        }

        return (await authorizationService.AuthorizeAsync(principal, resource: null, policy)).Succeeded;
    }

    private async Task<AuthorizationPolicy?> PolicyForAsync(AuthorizationMetadata authorization)
    {
        var roles = RolePolicies.GetOrAdd(
            string.Join('\n', authorization.Roles),
            static (_, declared) => declared.Count > 0
                ? new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireRole(declared).Build()
                : Authenticated,
            authorization.Roles);

        if (string.IsNullOrWhiteSpace(authorization.Policy))
        {
            return roles;
        }

        if (await policyProvider.GetPolicyAsync(authorization.Policy) is not { } named)
        {
            if (UnknownPolicies.TryAdd(authorization.Policy, 0))
            {
                LogUnknownPolicy(logger, authorization.Policy);
            }

            return null;
        }

        return AuthorizationPolicy.Combine(roles, named);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Authorization policy '{Policy}' is not defined on this host: capabilities requiring it are treated as not allowed. Define it here as the services that name it do.")]
    private static partial void LogUnknownPolicy(ILogger logger, string policy);
}

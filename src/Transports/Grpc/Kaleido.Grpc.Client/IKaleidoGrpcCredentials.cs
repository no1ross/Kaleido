using System.Security.Claims;

namespace Kaleido.Grpc.Client;

/// <summary>Host-owned gRPC credentials, obtained separately for service calls and calls made for an authenticated caller.</summary>
public interface IKaleidoGrpcCredentials
{
    /// <summary>Obtains this service's authorization value for its own Registry and health calls.</summary>
    /// <param name="cancellationToken">Cancels credential acquisition.</param>
    /// <returns>The authorization value, or null when the host intentionally sends no credential.</returns>
    ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken);

    /// <summary>Obtains the credential the host will use for this authenticated caller, forwarding or exchanging according to host policy.</summary>
    /// <param name="caller">The authenticated inbound principal, never derived from gRPC metadata alone.</param>
    /// <param name="inboundAuthorization">The caller's inbound authorization value, if present; do not log it.</param>
    /// <param name="cancellationToken">Cancels credential acquisition.</param>
    /// <returns>The caller-scoped authorization value; null refuses the outbound call.</returns>
    ValueTask<string?> CallerAuthorizationAsync(ClaimsPrincipal caller, string? inboundAuthorization, CancellationToken cancellationToken);
}

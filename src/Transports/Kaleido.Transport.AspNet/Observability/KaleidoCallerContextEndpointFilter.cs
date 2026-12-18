using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kaleido.Transport.AspNet.Observability;

/// <summary>
/// Completes the caller fields on the ambient
/// <see cref="KaleidoCorrelationContext"/> once the host's authentication
/// middleware has populated <c>HttpContext.User</c>. Runs inside endpoint
/// execution — always after auth middleware — so caller identity is derived
/// from the authenticated principal, never from headers. Positional ordering
/// makes registration order irrelevant.
/// </summary>
internal sealed class KaleidoCallerContextEndpointFilter
    : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        context.HttpContext.InitializeKaleidoCaller();

        return await next(context);
    }
}

internal static class KaleidoCallerContextHttpContextExtensions
{
    private const string SubjectClaimType = "sub";
    private static readonly Action<ILogger, Exception?> LogIgnoredChain =
        LoggerMessage.Define(LogLevel.Warning, new EventId(574, "IgnoredCallerChain"),
            "Ignoring untrusted or malformed caller chain header");

    /// <summary>
    /// Sets the caller (name, subject id and acting app) on the request's <see cref="KaleidoCorrelationContext"/>
    /// from the authenticated <c>HttpContext.User</c>. Kaleido's endpoints do this through
    /// <see cref="KaleidoCallerContextEndpointFilter"/>; in-host consumers reached through other
    /// endpoints (e.g. the registry service called by the MCP adapter) do it before authorizing.
    /// </summary>
    public static void InitializeKaleidoCaller(this HttpContext httpContext)
    {
        var initializer =
            httpContext.RequestServices
                .GetService<IKaleidoCorrelationContextInitializer>();

        var accessor =
            httpContext.RequestServices
                .GetService<IKaleidoCorrelationContextAccessor>();

        if (initializer is null || accessor is null)
        {
            return;
        }

        var user = httpContext.User;

        // The caller's principal and presented credential, for the outgoing clients: a call made for
        // this caller is authorized as this caller (ADR 0022).
        httpContext.RequestServices
            .GetService<IKaleidoInboundCallerAccessor>()?
            .Set(user, httpContext.Request.Headers.Authorization.ToString());
        var authenticated = user.Identity?.IsAuthenticated == true;
        var callerName =
            authenticated
                ? user.Identity?.Name
                : null;

        // The stable subject id, passed through as the principal provides it: "sub" (as issued by
        // OpenID Connect providers when the handler keeps the claim type), else NameIdentifier.
        var callerId =
            authenticated
                ? (user.FindFirst(SubjectClaimType) ?? user.FindFirst(ClaimTypes.NameIdentifier))?.Value
                : null;

        // The application acting for the caller on this hop, from the principal only (ADR 0022).
        var callerActor = authenticated ? ActorOf(user) : null;
        var callerChain = ReadCallerChain(httpContext, callerActor);
        Activity.Current?.SetTag(KaleidoTelemetryTags.CallerActor, callerActor);
        Activity.Current?.SetTag(KaleidoTelemetryTags.CallerChain, JsonSerializer.Serialize(callerChain));

        initializer.Initialize(
            accessor.Current with
            {
                CallerName = callerName,
                CallerId = callerId,
                CallerActor = callerActor,
                CallerChain = callerChain,
            });
    }

    // RFC 8693 "act" (a JSON object naming the nearest actor's "sub", or a plain value), after the authorized
    // party ("azp", OpenID Connect); Entra ID's "appid" is not an entry identity.
    private static string? ActorOf(ClaimsPrincipal user)
    {
        if (user.FindFirst("azp")?.Value is { } azp && ValidPart(azp))
        {
            return azp;
        }

        return user.FindFirst("act")?.Value is { } act ? SubjectOf(act) : null;
    }

    private static IReadOnlyList<string> ReadCallerChain(HttpContext context, string? entry)
    {
        IReadOnlyList<string> restart = entry is { Length: > 0 } && ValidPart(entry) ? [entry] : [];
        var header = context.Request.Headers[KaleidoCorrelationHeaders.CallerChain];
        if (header.Count == 0)
        {
            return restart;
        }

        var options = context.RequestServices.GetService<KaleidoHttpServerOptions>();
        var address = context.Connection.RemoteIpAddress;
        var trusted = context.User.Identity?.IsAuthenticated == true && address is not null
            && ((context.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() == true && IPAddress.IsLoopback(address))
                || options?.CallerChain.TrustedNetworks.Any(network => IPNetwork.TryParse(network, out var parsed) && parsed.Contains(address)) == true);
        if (trusted && header.Count == 1 && header[0] is { Length: <= 1024 } raw)
        {
            try
            {
                var chain = JsonSerializer.Deserialize<string[]>(raw);
                if (chain is { Length: > 0 and <= 16 } && chain.All(ValidPart))
                {
                    return chain;
                }
            }
            catch (JsonException)
            {
                return IgnoreChain(context, restart);
            }
        }

        return IgnoreChain(context, restart);
    }

    private static IReadOnlyList<string> IgnoreChain(HttpContext context, IReadOnlyList<string> restart)
    {
        if (context.RequestServices.GetService<ILogger<KaleidoCallerContextEndpointFilter>>() is { } logger)
        {
            LogIgnoredChain(logger, null);
        }
        return restart;
    }

    private static bool ValidPart(string? part) =>
        part is { Length: > 0 and <= 128 }
        && part.All(c => !char.IsControl(c) && !char.IsWhiteSpace(c));

    private static string? SubjectOf(string act)
    {
        if (!act.TrimStart().StartsWith('{'))
        {
            return ValidPart(act) ? act : null;
        }

        try
        {
            using var document = JsonDocument.Parse(act);
            var subject = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("sub", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
            return ValidPart(subject) ? subject : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

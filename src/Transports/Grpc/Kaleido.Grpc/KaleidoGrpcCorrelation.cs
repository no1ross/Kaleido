using System.Security.Claims;
using System.Text.Json;
using Grpc.Core;
using Kaleido.Exceptions;
using Kaleido.Observability;

namespace Kaleido.Grpc;

internal interface IKaleidoGrpcCorrelation
{
    KaleidoCorrelationContext Read(Metadata headers, ClaimsPrincipal principal, string fallbackRequestId,
        bool trustIdentity, Guid? explicitProcessId = null);

    Metadata Stamp(KaleidoCorrelationContext current, string? localServiceName, Guid? explicitProcessId = null);
}

/// <summary>Converts bounded gRPC metadata and authenticated principal claims to/from neutral correlation context.</summary>
internal sealed class KaleidoGrpcCorrelation(IKaleidoCorrelationContextAccessor active) : IKaleidoGrpcCorrelation
{
    private const int MaxValueLength = 256;

    /// <summary>Reads one inbound gRPC hop without treating metadata as a trusted identity.</summary>
    /// <param name="headers">Incoming gRPC metadata.</param>
    /// <param name="principal">The already authenticated host principal; caller claims come only from here.</param>
    /// <param name="fallbackRequestId">The request's host-generated trace id when no trusted id is supplied.</param>
    /// <param name="trustIdentity">Whether the host permits forwarded correlation identifiers for this principal.</param>
    /// <param name="explicitProcessId">A validated Process body id, if an execution/read request supplied one.</param>
    /// <returns>The sanitized correlation for this hop.</returns>
    public KaleidoCorrelationContext Read(Metadata headers, ClaimsPrincipal principal, string fallbackRequestId,
        bool trustIdentity, Guid? explicitProcessId = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(principal);
        var inboundProcess = ReadGuid(headers, KaleidoGrpcMetadataNames.ProcessId);
        if (explicitProcessId is { } selected && inboundProcess is { } forwarded && selected != forwarded)
        {
            throw new KaleidoValidationException(GrpcCorrelationErrorCodes.InvalidMetadata,
                "The Process id metadata does not match the request.");
        }

        var authenticated = principal.Identity?.IsAuthenticated == true;
        return new KaleidoCorrelationContext
        {
            RequestId = (trustIdentity ? ReadString(headers, KaleidoGrpcMetadataNames.RequestId) : null)
                ?? Sanitize(fallbackRequestId) ?? Sanitize(active.Current.RequestId) ?? Guid.NewGuid().ToString("D"),
            ProcessId = explicitProcessId ?? inboundProcess,
            Origin = trustIdentity ? ReadString(headers, KaleidoGrpcMetadataNames.Origin) : null,
            OriginTool = trustIdentity ? ReadString(headers, KaleidoGrpcMetadataNames.OriginTool) : null,
            CallingProcessorName = trustIdentity ? ReadString(headers, KaleidoGrpcMetadataNames.CallingProcessor) : null,
            CallingStepName = trustIdentity ? ReadString(headers, KaleidoGrpcMetadataNames.CallingStep) : null,
            CallerId = authenticated ? principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value : null,
            CallerName = authenticated ? principal.Identity?.Name : null,
            CallerActor = authenticated ? ActorOf(principal) : null,
        };
    }

    /// <summary>Stamps only sanitized end-to-end values and the current local step's per-hop identity.</summary>
    /// <param name="current">The transport-neutral correlation of the current hop.</param>
    /// <param name="localServiceName">The sending service, needed to name an executing step.</param>
    /// <param name="explicitProcessId">A target process id that overrides the ambient one.</param>
    /// <returns>gRPC metadata for the outbound capability call, without credentials or target routing.</returns>
    public Metadata Stamp(KaleidoCorrelationContext current, string? localServiceName, Guid? explicitProcessId = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        var metadata = new Metadata();
        Add(metadata, KaleidoGrpcMetadataNames.RequestId, current.RequestId);
        Add(metadata, KaleidoGrpcMetadataNames.Origin, current.Origin);
        Add(metadata, KaleidoGrpcMetadataNames.OriginTool, current.OriginTool);
        if ((explicitProcessId ?? current.ProcessId) is { } id)
        {
            metadata.Add(KaleidoGrpcMetadataNames.ProcessId, id.ToString("D"));
        }

        if (Sanitize(localServiceName) is { } processor && Sanitize(current.ExecutingStepName) is { } step)
        {
            metadata.Add(KaleidoGrpcMetadataNames.CallingProcessor, processor);
            metadata.Add(KaleidoGrpcMetadataNames.CallingStep, step);
        }

        return metadata;
    }

    private static void Add(Metadata metadata, string key, string? value)
    {
        if (Sanitize(value) is { } valid)
        {
            metadata.Add(key, valid);
        }
    }

    private static string? ReadString(Metadata headers, string key)
    {
        var matches = headers.Where(entry => string.Equals(entry.Key, key, StringComparison.Ordinal)).Take(2).ToArray();
        return matches.Length == 1 ? Sanitize(matches[0].Value) : null;
    }

    private static Guid? ReadGuid(Metadata headers, string key)
    {
        var values = headers.Where(entry => string.Equals(entry.Key, key, StringComparison.Ordinal)).Take(2).ToArray();
        if (values.Length > 1)
        {
            throw new KaleidoValidationException(GrpcCorrelationErrorCodes.InvalidMetadata,
                "The Process id metadata must contain only one UUID.");
        }

        var value = values.Length == 1 ? Sanitize(values[0].Value) : null;
        if (value is null)
        {
            return null;
        }

        return Guid.TryParse(value, out var id) ? id
            : throw new KaleidoValidationException(GrpcCorrelationErrorCodes.InvalidMetadata,
                "The Process id metadata must be a UUID.");
    }

    private static string? Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var sanitized = new string(value.Where(character => character is >= (char)0x20 and <= (char)0x7e).ToArray()).Trim();
        return sanitized.Length == 0 ? null : sanitized.Length <= MaxValueLength ? sanitized : sanitized[..MaxValueLength];
    }

    private static string? ActorOf(ClaimsPrincipal principal)
    {
        if (principal.FindFirst("act")?.Value is not { } actor)
        {
            return principal.FindFirst("azp")?.Value ?? principal.FindFirst("appid")?.Value;
        }

        if (!actor.TrimStart().StartsWith('{'))
        {
            return actor;
        }

        try
        {
            using var document = JsonDocument.Parse(actor);
            return document.RootElement.TryGetProperty("sub", out var subject) && subject.ValueKind == JsonValueKind.String
                ? subject.GetString() ?? actor : actor;
        }
        catch (JsonException)
        {
            return actor;
        }
    }
}

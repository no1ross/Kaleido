namespace Kaleido.Grpc;

/// <summary>Shared gRPC metadata keys; target selectors are routing hints, never caller authorization.</summary>
public static class KaleidoGrpcMetadataNames
{
    /// <summary>The end-to-end request id propagated by a gRPC client.</summary>
    public const string RequestId = "x-kaleido-request-id";

    /// <summary>The process instance associated with this hop.</summary>
    public const string ProcessId = "x-kaleido-process-id";

    /// <summary>The front door of the request, forwarded end-to-end as an audit hint.</summary>
    public const string Origin = "x-kaleido-origin";

    /// <summary>The front door's name for the original tool, forwarded end-to-end.</summary>
    public const string OriginTool = "x-kaleido-origin-tool";

    /// <summary>The processor whose step made this hop; never forwarded unchanged to another hop.</summary>
    public const string CallingProcessor = "x-kaleido-calling-processor";

    /// <summary>The calling processor's executing step; never forwarded unchanged to another hop.</summary>
    public const string CallingStep = "x-kaleido-calling-step";

    /// <summary>The target service chosen from Registry V1 for a deployment-managed central gateway.</summary>
    public const string TargetService = "x-kaleido-target-service";

    /// <summary>The exact pinned target service version on a central gateway call.</summary>
    public const string TargetVersion = "x-kaleido-target-version";
}

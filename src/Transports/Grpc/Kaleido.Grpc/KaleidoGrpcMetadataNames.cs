namespace Kaleido.Grpc;

/// <summary>Shared gRPC metadata keys; target selectors are routing hints, never caller authorization.</summary>
public static class KaleidoGrpcMetadataNames
{
    /// <summary>The end-to-end request id propagated by a gRPC client.</summary>
    public const string RequestId = "x-kaleido-request-id";

    /// <summary>The target service chosen from Registry V1 for a deployment-managed central gateway.</summary>
    public const string TargetService = "x-kaleido-target-service";

    /// <summary>The exact pinned target service version on a central gateway call.</summary>
    public const string TargetVersion = "x-kaleido-target-version";
}

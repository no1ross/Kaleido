namespace Kaleido.Grpc;

/// <summary>Stable error codes for invalid inbound gRPC correlation metadata.</summary>
public static class GrpcCorrelationErrorCodes
{
    /// <summary>The Process correlation id was not a UUID or disagreed with the typed request body.</summary>
    public const string InvalidMetadata = "grpc_invalid_correlation";
}

namespace Kaleido.Hosting.Grpc.FunctionalTests.Scenarios;

[ProcessStep(DisplayName = "Review order", Description = "Review a gRPC-only hosted order")]
[KaleidoAuthorization(Roles = "reviewer")]
public sealed record ReviewOrderStep : IProcessStep
{
    public required string Code { get; init; }
}

namespace Kaleido.Process.Grpc.Server.FunctionalTests.Scenarios;

[ProcessStep(DisplayName = "Review order", Description = "Review the submitted test order")]
[KaleidoAuthorization(Roles = "reviewer")]
public sealed record ReviewOrderStep : IProcessStep
{
    public required string Code { get; init; }
}

namespace Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios;

[ProcessStep(DisplayName = "Review order", Description = "Review a dual-transport hosted order")]
[KaleidoAuthorization(Roles = "reviewer")]
public sealed record ReviewOrderStep : IProcessStep
{
    public required string Code { get; init; }
}

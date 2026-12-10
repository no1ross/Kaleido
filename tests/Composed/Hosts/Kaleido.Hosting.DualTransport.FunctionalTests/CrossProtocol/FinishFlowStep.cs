namespace Kaleido.Hosting.DualTransport.FunctionalTests.CrossProtocol;

[ProcessStep(DisplayName = "Finish flow", Description = "Complete the same Process state over gRPC")]
[KaleidoAuthorization(Roles = "reviewer")]
[DependsOn<BeginFlowStep>]
public sealed record FinishFlowStep : IProcessStep;

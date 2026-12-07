namespace Kaleido.Hosting.DualTransport.FunctionalTests.CrossProtocol;

[ProcessStep(DisplayName = "Begin flow", Description = "Create one Process state over HTTP")]
[KaleidoAuthorization(Roles = "reviewer")]
public sealed record BeginFlowStep : IProcessStep;

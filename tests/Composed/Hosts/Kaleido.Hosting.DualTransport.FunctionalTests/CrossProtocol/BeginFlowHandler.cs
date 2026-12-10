namespace Kaleido.Hosting.DualTransport.FunctionalTests.CrossProtocol;

public sealed class BeginFlowHandler : IProcessStepHandler<BeginFlowStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(BeginFlowStep step, ProcessStepContext context,
        CancellationToken cancellationToken) => Task.FromResult(ProcessStepHandlerResult.Success<FinishFlowStep>());
}

namespace Kaleido.Hosting.DualTransport.FunctionalTests.CrossProtocol;

public sealed class FinishFlowHandler : IProcessStepHandler<FinishFlowStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(FinishFlowStep step, ProcessStepContext context,
        CancellationToken cancellationToken) => Task.FromResult(ProcessStepHandlerResult.Complete());
}

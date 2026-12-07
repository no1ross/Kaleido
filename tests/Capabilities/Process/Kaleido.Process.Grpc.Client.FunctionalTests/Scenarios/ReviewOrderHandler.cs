namespace Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios;

public sealed class ReviewCounter
{
    public int Calls { get; private set; }

    public void Record() => Calls++;
}

public sealed class ReviewOrderHandler(ReviewCounter counter) : IProcessStepHandler<ReviewOrderStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(ReviewOrderStep step, ProcessStepContext context,
        CancellationToken cancellationToken)
    {
        counter.Record();
        return Task.FromResult(ProcessStepHandlerResult.Success());
    }
}

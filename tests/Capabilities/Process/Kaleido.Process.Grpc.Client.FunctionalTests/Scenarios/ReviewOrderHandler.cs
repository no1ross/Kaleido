using Kaleido.Observability;

namespace Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios;

public sealed class ReviewCounter
{
    public int Calls { get; private set; }

    public KaleidoCorrelationContext? Observed { get; private set; }

    public void Record(KaleidoCorrelationContext context)
    {
        Calls++;
        Observed = context;
    }
}

public sealed class ReviewOrderHandler(ReviewCounter counter, IKaleidoCorrelationContextAccessor correlation) : IProcessStepHandler<ReviewOrderStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(ReviewOrderStep step, ProcessStepContext context,
        CancellationToken cancellationToken)
    {
        counter.Record(correlation.Current);
        return Task.FromResult(ProcessStepHandlerResult.Success());
    }
}

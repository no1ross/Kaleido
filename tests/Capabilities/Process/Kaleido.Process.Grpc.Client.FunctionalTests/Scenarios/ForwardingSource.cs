namespace Kaleido.Process.Grpc.Client.FunctionalTests.Scenarios;

public sealed record ForwardingRecord : IQueryContext
{
    public string ProcessId { get; init; } = string.Empty;
}

[QuerySource(DisplayName = "Forwarded process", Description = "A scoped caller crossing two real gRPC capability servers")]
[KaleidoAuthorization(Roles = "reader")]
public sealed class ForwardingSource(IKaleidoProcessorClientFactory processors) : IQuerySourceAsync<ForwardingRecord>
{
    public async Task<IQueryable<ForwardingRecord>> CreateQueryAsync(QueryExecutionContext executionContext,
        CancellationToken cancellationToken)
    {
        var result = await processors.GetClient("clinic", "1").ExecuteStepAsync(
            new ReviewOrderStep { Code = "one" }, processId: null, idempotencyKey: Guid.NewGuid().ToString("N"), cancellationToken: cancellationToken);
        return new[] { new ForwardingRecord { ProcessId = result.ProcessId.ToString("D") } }.AsQueryable();
    }
}

using System.Text.Json;
using Grpc.Core;
using Kaleido.Grpc.V1;
using Kaleido.Hosting.Http.FunctionalTests.Scenarios;

namespace Kaleido.Grpc.FunctionalTests;

public sealed class ProcessSpikeService(IProcessorRuntime runtime) : KaleidoProcess.KaleidoProcessBase
{
    public override async Task<ProcessExecuteReply> Execute(ProcessExecuteRequest request, ServerCallContext context)
    {
        var submitted = request.Steps.Single();
        if (submitted.StepName != nameof(ReviewOrderStep))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown step."));
        }

        var step = JsonSerializer.Deserialize<ReviewOrderStep>(submitted.InputJson.ToByteArray(), JsonSerializerOptions.Web)
            ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "Missing step input."));
        var processId = string.IsNullOrEmpty(request.ProcessId) ? (Guid?)null : Guid.Parse(request.ProcessId);
        var result = await runtime.ExecuteAsync(ProcessRequest.ForStep(step, processId), context.CancellationToken);
        var reply = new ProcessExecuteReply
        {
            ProcessId = result.ProcessId.ToString("D"),
            ServiceVersion = result.ServiceVersion ?? string.Empty,
            State = result.State.ToString(),
            RequiredStep = result.RequiredStep ?? string.Empty,
        };
        reply.AvailableSteps.Add(result.AvailableSteps);
        reply.Steps.Add(result.Steps.Select(outcome => new ProcessStepOutcome
        {
            StepName = outcome.StepName,
            Status = outcome.ExecutionStatus.ToString(),
        }));
        return reply;
    }
}

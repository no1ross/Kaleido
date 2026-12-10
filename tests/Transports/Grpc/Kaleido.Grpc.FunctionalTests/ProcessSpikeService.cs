using System.Text.Json;
using Grpc.Core;
using Kaleido.Hosting.Http.FunctionalTests.Scenarios;
using Kaleido.Process.Grpc.V1;

namespace Kaleido.Grpc.FunctionalTests;

internal sealed class ProcessSpikeService(IProcessorRuntime runtime) : KaleidoProcess.KaleidoProcessBase
{
    public override async Task<ProcessExecuteReplyV1> Execute(ProcessExecuteRequestV1 request, ServerCallContext context)
    {
        var submitted = request.Steps.Single();
        if (submitted.StepName != nameof(ReviewOrderStep))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown step."));
        }

        var step = JsonSerializer.Deserialize<ReviewOrderStep>(submitted.InputJson.Span, JsonSerializerOptions.Web)
            ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "Missing step input."));
        var processId = request.HasProcessId ? Guid.Parse(request.ProcessId) : (Guid?)null;
        var result = await runtime.ExecuteAsync(ProcessRequest.ForStep(step, processId), context.CancellationToken);
        var wire = new ProcessResultV1
        {
            ProcessId = result.ProcessId.ToString("D"),
            State = result.State.ToString(),
        };
        if (result.ServiceVersion is { } version)
        {
            wire.ServiceVersion = version;
        }

        if (result.RequiredStep is { } required)
        {
            wire.RequiredStep = required;
        }

        wire.AvailableSteps.Add(result.AvailableSteps);
        wire.Steps.Add(result.Steps.Select(outcome => new ProcessStepResultV1
        {
            StepName = outcome.StepName,
            CandidateStatus = outcome.CandidateStatus.ToString(),
            IncludedInExecutionPlan = outcome.IncludedInExecutionPlan,
            ExecutionStatus = outcome.ExecutionStatus.ToString(),
        }));
        return new ProcessExecuteReplyV1 { Result = wire };
    }
}

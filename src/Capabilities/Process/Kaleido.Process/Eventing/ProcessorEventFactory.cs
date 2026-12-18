using Kaleido.Process.Context;

namespace Kaleido.Process.Eventing;

internal interface IProcessorEventFactory
{
    KaleidoEventEnvelope<ProcessCreated, ProcessEventContext> CreateProcessCreated(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        ProcessRequest request);

    KaleidoEventEnvelope<PlanBuilt, ProcessEventContext> CreatePlanBuilt(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        ProcessRequest request,
        ExecutionPlanResult plan,
        int executableCount);

    KaleidoEventEnvelope<StepCompleted, ProcessEventContext> CreateStepCompleted(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        StepCandidate candidate,
        ProcessExecutionOutcome outcome,
        ExecutionDecisionType decision,
        StepInvocationResult result);

    KaleidoEventEnvelope<ExecutionCompleted, ProcessEventContext> CreateExecutionCompleted(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        ProcessExecutionResult executionResult);
}

internal sealed class ProcessorEventFactory(
    KaleidoServiceOptions serviceOptions)
    : IProcessorEventFactory
{
    // processVersion: the version of the state the event describes (#552). A transition's event is
    // prepared before its save, which stores the context with its version incremented by one.
    private ProcessEventContext CreateContext(KaleidoCorrelationContext correlation, string stepName, Guid processId, long processVersion) =>
        new()
        {
            RequestId = correlation.RequestId,
            ServiceName = serviceOptions.ServiceName,
            ServiceVersion = serviceOptions.ServiceVersion,
            ProcessId = processId,
            ProcessVersion = processVersion,
            StepName = stepName,
            ProcessorInstanceId = serviceOptions.InstanceId.ToString(),
            CallingProcessorName = correlation.CallingProcessorName,
            CallingStepName = correlation.CallingStepName,
            Caller = correlation.Caller,
            CallerActor = correlation.CallerActor,
            CallerChain = correlation.CallerChain,
            Origin = correlation.Origin,
            OriginTool = correlation.OriginTool,
        };

    public KaleidoEventEnvelope<ProcessCreated, ProcessEventContext> CreateProcessCreated(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        ProcessRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        var submittedStepNames =
            request.Processor.Steps.Keys.ToArray();

        var @event = new ProcessCreated
        {
            OccurredOn = DateTimeOffset.UtcNow,
            State = context.State,
            CreatedUtc = context.CreatedUtc,
            UpdatedUtc = context.UpdatedUtc,
            SubmittedStepNames = submittedStepNames,
            SubmittedStepCount = submittedStepNames.Length,
        };

        return new KaleidoEventEnvelope<ProcessCreated, ProcessEventContext>
        {
            EventType = ProcessEventTypes.ProcessCreated,
            Context = CreateContext(correlation, submittedStepNames.FirstOrDefault() ?? string.Empty, context.ProcessId, context.Version + 1),
            Event = @event,
        };
    }

    public KaleidoEventEnvelope<PlanBuilt, ProcessEventContext> CreatePlanBuilt(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        ProcessRequest request,
        ExecutionPlanResult plan,
        int executableCount)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);

        var submittedStepNames =
            request.Processor.Steps.Keys.ToArray();

        var @event = new PlanBuilt
        {
            OccurredOn = DateTimeOffset.UtcNow,
            State = context.State,
            RequiredStep = context.RequiredStep,
            RequiredInformationRequest = context.RequiredInformationRequest,
            TargetProcessorName = context.TargetProcessorName,
            TargetProcessorVersion = context.TargetProcessorVersion,
            AvailableSteps = context.AvailableSteps,
            SubmittedStepNames = submittedStepNames,
            SubmittedStepCount = submittedStepNames.Length,
            CandidateCount = plan.Candidates.Count,
            ExecutableCount = executableCount,
            Candidates =
                plan.Candidates
                    .Select(
                        candidate => new PlanBuiltCandidate
                        {
                            StepName = candidate.StepName,
                            CandidateStatus = candidate.Status,
                            IncludedInExecutionPlan = candidate.IncludedInExecutionPlan,
                            Messages =
                                candidate.Messages
                                    .Select(
                                        message => new PlanBuiltCandidateMessage
                                        {
                                            Type = message.Type,
                                            Code = message.Code,
                                            Message = message.Message,
                                        })
                                    .ToArray(),
                        })
                    .ToArray(),
        };

        return new KaleidoEventEnvelope<PlanBuilt, ProcessEventContext>
        {
            EventType = ProcessEventTypes.ProcessPlanBuilt,
            Context = CreateContext(correlation, submittedStepNames.FirstOrDefault() ?? string.Empty, context.ProcessId, context.Version),
            Event = @event,
        };
    }

    public KaleidoEventEnvelope<StepCompleted, ProcessEventContext> CreateStepCompleted(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        StepCandidate candidate,
        ProcessExecutionOutcome outcome,
        ExecutionDecisionType decision,
        StepInvocationResult result)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(result);

        var stepContext =
            context.FindStep(candidate.StepName);

        var @event = new StepCompleted
        {
            OccurredOn = DateTimeOffset.UtcNow,
            StepName = candidate.StepName,
            Request = candidate.Step,
            Response = outcome.Response,
            DecisionType = decision,
            Status = outcome.Status,
            BusinessMessages = outcome.BusinessMessages,
            RuntimeMessages = outcome.RuntimeMessages,
            ProcessState = context.State,
            RequiredStep = context.RequiredStep,
            RequiredInformationRequest = context.RequiredInformationRequest,
            TargetProcessorName = context.TargetProcessorName,
            TargetProcessorVersion = context.TargetProcessorVersion,
            AvailableSteps = context.AvailableSteps,
            StepLatestRequestId = stepContext?.LatestRequestId,
            StepLastExecuted = stepContext?.LastExecuted,
        };

        return new KaleidoEventEnvelope<StepCompleted, ProcessEventContext>
        {
            EventType = ProcessEventTypes.ProcessStepCompleted,
            Context = CreateContext(correlation, candidate.StepName, context.ProcessId, context.Version + 1),
            Event = @event,
        };
    }

    public KaleidoEventEnvelope<ExecutionCompleted, ProcessEventContext> CreateExecutionCompleted(
        KaleidoCorrelationContext correlation,
        ProcessContext context,
        ProcessExecutionResult executionResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(executionResult);

        var @event = new ExecutionCompleted
        {
            OccurredOn = DateTimeOffset.UtcNow,
            State = executionResult.State,
            RequiredStep = executionResult.RequiredStep,
            RequiredInformationRequest = executionResult.RequiredInformationRequest,
            TargetProcessorName = executionResult.TargetProcessorName,
            TargetProcessorVersion = executionResult.TargetProcessorVersion,
            AvailableSteps = executionResult.AvailableSteps,
            ExecutedStepCount = executionResult.Outcomes.Count,
        };

        return new KaleidoEventEnvelope<ExecutionCompleted, ProcessEventContext>
        {
            EventType = ProcessEventTypes.ProcessExecutionCompleted,
            Context = CreateContext(correlation, string.Empty, executionResult.ProcessId, executionResult.Version),
            Event = @event,
        };
    }
}

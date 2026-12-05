using System.Globalization;
using Kaleido.Process.Context;
using Kaleido.Process.Registry;

namespace Kaleido.Process.Execution;

internal interface IStepExecutionEvaluator
{
    ExecutionDecision Evaluate(
        StepCandidate currentCandidate,
        StepInvocationResult result,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context);
}

internal sealed class StepExecutionEvaluator(
    IStepAvailabilityResolver availabilityResolver,
    IProcessV1Definitions definitions,
    IInformationValidator informationValidator,
    KaleidoServiceOptions serviceOptions)
    : IStepExecutionEvaluator
{

    public ExecutionDecision Evaluate(
        StepCandidate currentCandidate,
        StepInvocationResult result,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(currentCandidate);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(context);

        if (Concluded(currentCandidate, result) is { } concluded)
        {
            return concluded;
        }

        if (result.RequiredStep is not null)
        {
            var requiredDefinition = definitions.Find(result.RequiredStep);

            if (requiredDefinition is null)
            {
                return ExecutionDecision.ProcessViolation(
                    StepProcessingMessage.Error(
                        ProcessorErrorCodes.RequiredStepNotAllowed,
                        $"'{result.RequiredStep.Name}' is not a registered step in this processor and cannot be required from '{currentCandidate.StepName}'."));
            }

            return requiredDefinition.Behavior.Purpose is "information"
                ? EvaluateRequiredInformation(
                    currentCandidate,
                    requiredDefinition.Id,
                    result.InformationRequest,
                    candidates,
                    context)
                : EvaluateRequiredStep(
                    currentCandidate,
                    requiredDefinition.Id,
                    candidates,
                    context);
        }

        return EvaluateAvailableSteps(
            currentCandidate,
            candidates,
            context);
    }

    // A result that decides the process by itself, whatever the step graph offers; null otherwise.
    private ExecutionDecision? Concluded(
        StepCandidate currentCandidate,
        StepInvocationResult result)
    {
        if (result.Rejected)
        {
            return ExecutionDecision.Rejected();
        }

        if (!result.Succeeded)
        {
            return ExecutionDecision.BusinessFailure();
        }

        // The handler completed the whole process: nothing more runs, whatever the rules still offer (#534).
        if (result.CompletesProcess)
        {
            return ExecutionDecision.Complete();
        }

        return result.HandOff is { } handOff
            ? EvaluateHandOff(currentCandidate, handOff)
            : null;
    }

    // A handoff gives the process to another service, with that service's answer (#198): this
    // service itself is not one (#522), and the answer must show the target took the process over.
    private ExecutionDecision EvaluateHandOff(
        StepCandidate currentCandidate,
        HandOffContinuation handOff)
    {
        var target = handOff.TargetProcessorName;

        var problem =
            string.Equals(target, serviceOptions.ServiceName, StringComparison.OrdinalIgnoreCase)
                ? $"'{currentCandidate.StepName}' handed the process off to '{target}', which is this service; hand off to another service, or continue with a step of this one."
            : !KaleidoServiceOptions.IsValidServiceVersion(handOff.TargetProcessorVersion)
                ? $"'{currentCandidate.StepName}' handed the process off to '{target}' without its service version; a continuing process cannot route by name alone."
            : !handOff.Succeeded || handOff.Rejected
                ? $"'{currentCandidate.StepName}' handed the process off to '{target}', but the step it ran there did not complete, so '{target}' did not take the process over; reject the step instead."
            : handOff.RequiredStep is { } required && handOff.AvailableSteps.Contains(required, StringComparer.OrdinalIgnoreCase)
                ? $"'{currentCandidate.StepName}' handed the process off to '{target}' with an answer that both requires '{required}' and offers it as available."
            : null;

        return problem is null
            ? ExecutionDecision.HandOffTo(handOff)
            : ExecutionDecision.ProcessViolation(
                StepProcessingMessage.Error(
                    ProcessorErrorCodes.InvalidHandOff,
                    problem));
    }

    // An information step always waits for answers to the request presented now, so it never
    // continues straight into a candidate submitted in the same request.
    private ExecutionDecision EvaluateRequiredInformation(
        StepCandidate currentCandidate,
        string requiredStep,
        InformationRequest? informationRequest,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context)
    {
        if (informationRequest is null)
        {
            return ExecutionDecision.ProcessViolation(
                StepProcessingMessage.Error(
                    ProcessorErrorCodes.InformationRequestMissing,
                    $"'{requiredStep}' is an information step and must be required with an information request (RequireInformation), from '{currentCandidate.StepName}'."));
        }

        var problems =
            informationValidator.ValidateRequest(
                informationRequest);

        if (problems.Count > 0)
        {
            return ExecutionDecision.ProcessViolation(
                StepProcessingMessage.Error(
                    ProcessorErrorCodes.InformationRequestInvalid,
                    $"The information request from '{currentCandidate.StepName}' for '{requiredStep}' is not well-formed: {string.Join(' ', problems.Select(x => x.Message))}"));
        }

        // Every time questions are put is a new exchange, whatever the handler set (#442): answers to
        // an earlier exchange of the same questionnaire can then be told apart.
        return IsAvailable(currentCandidate, requiredStep, candidates, context)
            ? ExecutionDecision.AwaitingInformation(
                requiredStep,
                informationRequest with { ExchangeId = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) })
            : NotAValidNextStep(currentCandidate, requiredStep);
    }

    private ExecutionDecision EvaluateRequiredStep(
        StepCandidate currentCandidate,
        string requiredStep,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context)
    {
        if (!IsAvailable(currentCandidate, requiredStep, candidates, context))
        {
            return NotAValidNextStep(currentCandidate, requiredStep);
        }

        var nextCandidate =
            candidates.FirstOrDefault(
                x => string.Equals(
                    x.StepName,
                    requiredStep,
                    StringComparison.OrdinalIgnoreCase));

        if (nextCandidate is null)
        {
            return ExecutionDecision.AwaitingRequiredStep(
                requiredStep);
        }

        return ExecutionDecision.Continue(
            nextCandidate);
    }

    private ExecutionDecision EvaluateAvailableSteps(
        StepCandidate currentCandidate,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context)
    {
        var availableSteps =
            availabilityResolver.Resolve(
                currentCandidate,
                candidates,
                context);

        // Information steps only run against a request presented in an earlier outcome, so a
        // pre-submitted information step is never picked up here.
        var nextCandidate =
            candidates.FirstOrDefault(
                x => (x.Registration is not { } registration ||
                    definitions.Step(registration.StepType).Behavior.Purpose is not "information") &&
                     availableSteps.Any(a =>
                         string.Equals(
                             a,
                             x.StepName,
                             StringComparison.OrdinalIgnoreCase)));

        if (nextCandidate is not null)
        {
            return ExecutionDecision.Continue(
                nextCandidate);
        }

        // Offered steps never include information steps: they are only reachable as the
        // required step, with an information request (RequireInformation).
        var offeredSteps =
            availableSteps
                .Where(x => definitions.Find(x)?.Behavior.Purpose is not "information")
                .ToArray();

        if (offeredSteps.Length > 0)
        {
            return ExecutionDecision.AwaitingStepSelection(
                offeredSteps);
        }

        return ExecutionDecision.Complete();
    }

    private bool IsAvailable(
        StepCandidate currentCandidate,
        string step,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context) =>
        availabilityResolver
            .Resolve(currentCandidate, candidates, context)
            .Any(x => string.Equals(x, step, StringComparison.OrdinalIgnoreCase));

    private static ExecutionDecision NotAValidNextStep(
        StepCandidate currentCandidate,
        string requiredStep) =>
        ExecutionDecision.ProcessViolation(
            StepProcessingMessage.Error(
                ProcessorErrorCodes.RequiredStepNotAllowed,
                $"'{requiredStep}' is not a valid next step from '{currentCandidate.StepName}'."));
}

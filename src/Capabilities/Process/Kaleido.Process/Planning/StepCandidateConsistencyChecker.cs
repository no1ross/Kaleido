using Kaleido.Process.Context;
using Kaleido.Process.Registry;

namespace Kaleido.Process.Planning;

internal interface IStepCandidateConsistencyChecker
{
    void Validate(IReadOnlyCollection<StepCandidate> candidates, ProcessContext context);
}

internal sealed class StepCandidateConsistencyChecker(IProcessV1Definitions definitions) : IStepCandidateConsistencyChecker
{

    public void Validate(
        IReadOnlyCollection<StepCandidate> candidates, ProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var candidate in candidates)
        {
            if (candidate.Status ==
                StepCandidateStatus.Invalid)
            {
                continue;
            }

            ValidateHistoricalConsistency(
                candidate,
                context);

            if (candidate.Status ==
                StepCandidateStatus.Invalid)
            {
                continue;
            }

            ValidateDependencyConsistency(
                candidate,
                candidates,
                context);
        }
    }

    private void ValidateHistoricalConsistency(
        StepCandidate candidate,
        ProcessContext context)
    {
        var registration =
            candidate.Registration
            ?? throw new KaleidoFrameworkException(
                FrameworkErrorCodes.MissingRegistration,
                $"StepCandidate '{candidate.StepName}' has no Registration during consistency check.");

        var rule = definitions.Step(registration.StepType);
        var historicalStep =
            context.Steps.FirstOrDefault(
                x => string.Equals(x.StepName, rule.Id, StringComparison.OrdinalIgnoreCase));

        if (historicalStep is null)
        {
            return;
        }

        if (rule.Behavior.Repeatable)
        {
            candidate.AddInformation(
                ProcessorErrorCodes.RepeatableStep,
                $"Step '{candidate.StepName}' is repeatable and remains eligible for execution despite prior execution history.");

            return;
        }

        // A completed, non-repeatable step sent again is answered as done (pro_already_processed,
        // information) and kept out of the plan. This runs before the next-step checker, which would
        // otherwise refuse it as unavailable: a retry of a finished step is told it is done (#504).
        if (historicalStep.Status ==
            StepExecutionStatus.Completed)
        {
            candidate.Status =
                StepCandidateStatus.Satisfied;

            candidate.AddInformation(
                ProcessorErrorCodes.AlreadyProcessed,
                $"Step '{candidate.StepName}' was previously completed and did not require execution.");
        }
    }

    private void ValidateDependencyConsistency(
        StepCandidate candidate,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context)
    {
        var registration = candidate.Registration
            ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
                $"StepCandidate '{candidate.StepName}' has no Registration during dependency consistency check.");
        var rule = definitions.Step(registration.StepType);
        var dependencies = rule.Availability.DependsOn;

        foreach (var dependency in dependencies)
        {
            if (DependencySatisfiedByHistory(
                    dependency,
                    context))
            {
                continue;
            }

            if (DependencySatisfiedByCandidate(
                    dependency,
                    candidates))
            {
                continue;
            }

            candidate.MarkInvalid(
                ProcessorErrorCodes.DependencyNotSatisfied,
                $"Process step '{rule.Id}' " +
                $"requires process step '{dependency}' " +
                "to be completed before it can execute.");
        }
    }

    private static bool DependencySatisfiedByHistory(
        string dependency,
        ProcessContext context)
    {
        var historicalStep =
            context.Steps.FirstOrDefault(
                x => string.Equals(
                    x.StepName,
                    dependency,
                    StringComparison.OrdinalIgnoreCase));

        if (historicalStep is null)
        {
            return false;
        }

        return historicalStep.Status ==
               StepExecutionStatus.Completed;
    }

    private static bool DependencySatisfiedByCandidate(
        string dependency,
        IReadOnlyCollection<StepCandidate> candidates)
    {
        var dependencyCandidate =
            candidates.FirstOrDefault(
                x => string.Equals(x.StepName, dependency, StringComparison.OrdinalIgnoreCase));

        if (dependencyCandidate is null)
        {
            return false;
        }

        // Any candidate that successfully participates in planning
        // is considered capable of satisfying dependencies.
        // Only invalid candidates are excluded.
        return dependencyCandidate.Status !=
               StepCandidateStatus.Invalid;
    }
}

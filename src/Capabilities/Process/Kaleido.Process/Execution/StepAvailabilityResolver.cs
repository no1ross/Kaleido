using Kaleido.Contracts.Registry.V1;
using Kaleido.Process.Context;
using Kaleido.Process.Registry;

namespace Kaleido.Process.Execution;

internal interface IStepAvailabilityResolver
{
    IReadOnlyCollection<string> Resolve(
        StepCandidate currentCandidate,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context);

    /// <summary>
    /// The steps that may run now, before anything in the current request executes: the
    /// process rules applied to the steps already completed. Information steps are never
    /// included (they only run as the required step).
    /// </summary>
    IReadOnlyCollection<string> ResolveCurrent(
        ProcessContext context);
}

internal sealed class StepAvailabilityResolver(
    IProcessV1Definitions definitions)
    : IStepAvailabilityResolver
{

    public IReadOnlyCollection<string> Resolve(
        StepCandidate currentCandidate,
        IReadOnlyCollection<StepCandidate> candidates,
        ProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(currentCandidate);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(context);

        var completedSteps =
            GetCompletedStepNames(
                context);

        completedSteps.Add(
            currentCandidate.StepName);

        return Resolve(
            completedSteps);
    }

    public IReadOnlyCollection<string> ResolveCurrent(
        ProcessContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // An information step can't be submitted on its own: it only runs as the
        // required step, against the pending information request.
        return Resolve(
                GetCompletedStepNames(
                    context))
            .Where(x => definitions.Find(x)?.Behavior.Purpose is not "information")
            .ToArray();
    }

    private string[] Resolve(
        HashSet<string> completedSteps)
    {
        var registrations = definitions.Process().Steps;

        var filtered =
            registrations
                .Where(x =>
                    x.Behavior.Repeatable ||
                    !completedSteps.Contains(x.Id))
                .ToArray();

        var dependenciesSatisfied =
            filtered
                .Where(x =>
                    DependenciesSatisfied(
                        x,
                        completedSteps))
                .ToArray();

        var availableAfterSatisfied =
            dependenciesSatisfied
                .Where(x =>
                    AvailableAfterSatisfied(
                        x,
                        completedSteps))
                .ToArray();

        var availableUntilSatisfied =
            availableAfterSatisfied
                .Where(x =>
                    AvailableUntilSatisfied(
                        x,
                        completedSteps))
                .ToArray();

        return availableUntilSatisfied
            .Select(x => x.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static HashSet<string> GetCompletedStepNames(
        ProcessContext context)
    {
        return context.Steps
            .Where(x =>
                x.Status == StepExecutionStatus.Completed)
            .Select(x =>
                x.StepName)
            .ToHashSet(
                StringComparer.OrdinalIgnoreCase);
    }

    private static bool DependenciesSatisfied(StepDefinition step, HashSet<string> completedSteps) =>
        step.Availability.DependsOn.All(completedSteps.Contains);

    private static bool AvailableAfterSatisfied(StepDefinition step, HashSet<string> completedSteps) =>
        step.Availability.AvailableAfter.All(completedSteps.Contains);

    private static bool AvailableUntilSatisfied(StepDefinition step, HashSet<string> completedSteps) =>
        step.Availability.AvailableUntil.All(name => !completedSteps.Contains(name));
}

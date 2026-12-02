using Kaleido.Process.Registry;

namespace Kaleido.Process.Planning;

internal interface IStepCandidatePlanner
{
    IReadOnlyCollection<StepCandidate> Build(IReadOnlyCollection<StepCandidate> candidates);
}

internal sealed class StepCandidatePlanner(IProcessV1Definitions definitions) : IStepCandidatePlanner
{
    public IReadOnlyCollection<StepCandidate> Build(
        IReadOnlyCollection<StepCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var executableCandidates =
            candidates
                .Where(IsExecutable)
                .ToArray();

        var ordered =
            OrderByDependencies(
                executableCandidates);

        foreach (var candidate in ordered)
        {
            candidate.IncludedInExecutionPlan = true;
        }

        return ordered
            .Concat(candidates.Except(executableCandidates))
            .Distinct()
            .ToArray();
    }

    private static bool IsExecutable(
        StepCandidate candidate)
    {
        return candidate.Status ==
               StepCandidateStatus.Built;
    }

    private List<StepCandidate> OrderByDependencies(
        IReadOnlyCollection<StepCandidate> candidates)
    {
        var candidatesByName =
            candidates.ToDictionary(
                x => definitions.Step((x.Registration ?? throw new KaleidoFrameworkException(
                    FrameworkErrorCodes.MissingRegistration,
                    $"StepCandidate '{x.StepName}' has no Registration during dependency ordering.")).StepType).Id,
                StringComparer.OrdinalIgnoreCase);

        var ordered =
            new List<StepCandidate>();

        var visited =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            Visit(
                candidate,
                candidatesByName,
                visited,
                ordered);
        }

        return ordered;
    }

    private void Visit(
        StepCandidate candidate,
        IReadOnlyDictionary<string, StepCandidate> candidatesByName,
        HashSet<string> visited,
        List<StepCandidate> ordered)
    {
        var registration =
            candidate.Registration
            ?? throw new KaleidoFrameworkException(
                FrameworkErrorCodes.MissingRegistration,
                $"StepCandidate '{candidate.StepName}' has no Registration during dependency ordering.");

        var rule = definitions.Step(registration.StepType);

        if (!visited.Add(rule.Id))
        {
            return;
        }

        var dependencies = rule.Availability.DependsOn;

        foreach (var dependency in dependencies)
        {
            if (!candidatesByName.TryGetValue(
                    dependency,
                    out var dependencyCandidate))
            {
                continue;
            }

            Visit(
                dependencyCandidate,
                candidatesByName,
                visited,
                ordered);
        }

        ordered.Add(candidate);
    }
}

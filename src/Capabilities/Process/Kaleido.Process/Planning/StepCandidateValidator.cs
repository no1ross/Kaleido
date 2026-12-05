using Kaleido.Process.Registry;
using Kaleido.Registry;

namespace Kaleido.Process.Planning;

internal interface IStepCandidateValidator
{
    void Validate(IReadOnlyCollection<StepCandidate> candidates);
}

internal sealed class StepCandidateValidator(
    IProcessV1Definitions definitions,
    IRegistryV1ValueEvaluator evaluator) : IStepCandidateValidator
{
    public void Validate(IReadOnlyCollection<StepCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        foreach (var candidate in candidates)
        {
            if (candidate.Status is not StepCandidateStatus.Invalid)
            {
                ValidateCandidate(candidate);
            }
        }
    }

    private void ValidateCandidate(StepCandidate candidate)
    {
        var step = candidate.Step ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Candidate '{candidate.StepName}' does not contain a hydrated step.");
        var registration = candidate.Registration ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Candidate '{candidate.StepName}' has no registered CLR step type.");
        var definition = definitions.Step(registration.StepType);

        foreach (var input in definition.Inputs)
        {
            var value = definitions.Input(registration.StepType, input.Id).GetValue(step);
            foreach (var violation in evaluator.Validate(input, value, supplied: true, definitions))
            {
                candidate.Status = StepCandidateStatus.Invalid;
                candidate.AddError(Code(violation.Kind, input.Presence.Required),
                    $"Step input '{violation.Path}' is not valid ({violation.Kind}).");
            }
        }
    }

    private static string Code(RegistryV1ViolationKind kind, bool required) => kind switch
    {
        RegistryV1ViolationKind.Required => ProcessorErrorCodes.Required,
        RegistryV1ViolationKind.Null when required => ProcessorErrorCodes.Required,
        RegistryV1ViolationKind.Length or RegistryV1ViolationKind.Count => ProcessorErrorCodes.InvalidLength,
        RegistryV1ViolationKind.Range => ProcessorErrorCodes.OutOfRange,
        RegistryV1ViolationKind.Type => ProcessorErrorCodes.InvalidFormat,
        _ => ProcessorErrorCodes.ValidationFailed,
    };
}

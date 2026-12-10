using System.Text.Json;
using Kaleido.Process.Grpc.V1;

namespace Kaleido.Process.Grpc.Server;

internal interface IProcessGrpcInputMapper
{
    ProcessRequest FromWire(ProcessExecuteRequestV1 request);
}

internal sealed class ProcessGrpcInputMapper(IProcessorStepRegistry registry) : IProcessGrpcInputMapper
{
    private const int MaxDynamicValueBytes = 65_536;

    public ProcessRequest FromWire(ProcessExecuteRequestV1 request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid? processId = null;
        if (request.HasProcessId)
        {
            if (!Guid.TryParse(request.ProcessId, out var parsed))
            {
                throw Invalid("The Process id is not a valid UUID.");
            }

            processId = parsed;
        }

        var steps = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var submitted in request.Steps)
        {
            if (string.IsNullOrWhiteSpace(submitted.StepName) || steps.ContainsKey(submitted.StepName))
            {
                throw Invalid("Every submitted Process step must have one unique name.");
            }

            var registration = registry.Find(submitted.StepName)
                ?? throw new KaleidoValidationException(ProcessorErrorCodes.UnknownStep,
                    $"Process step '{submitted.StepName}' is not registered.");
            if (submitted.InputJson.Length is 0 or > MaxDynamicValueBytes)
            {
                throw Invalid($"Step '{submitted.StepName}' has no bounded input.");
            }

            try
            {
                steps.Add(submitted.StepName, JsonSerializer.Deserialize(submitted.InputJson.Span,
                    registration.StepType, ProcessGrpcJsonOptions.Options) ?? throw Invalid($"Step '{submitted.StepName}' has no input."));
            }
            catch (JsonException failure)
            {
                throw new KaleidoValidationException(ProcessorErrorCodes.InvalidRequest,
                    $"Step '{submitted.StepName}' has invalid input JSON.", failure);
            }
        }

        return new ProcessRequest { ProcessId = processId, Processor = new ProcessorRequest { Steps = steps } };
    }

    private static KaleidoValidationException Invalid(string message) => new(ProcessorErrorCodes.InvalidRequest, message);
}

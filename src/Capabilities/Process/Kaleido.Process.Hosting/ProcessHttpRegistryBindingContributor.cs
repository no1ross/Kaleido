using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Process.Hosting;

internal sealed class ProcessHttpRegistryBindingContributor : IProcessV1BindingContributor
{
    public ProcessDefinition Bind(ProcessDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        static BindingDefinition StepBinding(string id) => new()
        {
            Operation = "execute",
            Method = "POST",
            Path = ProcessContractUrls.ExecuteStep(id.ToLowerInvariant()),
        };

        return definition with
        {
            Bindings = [.. definition.Bindings,
                new BindingDefinition
                {
                    Operation = "execute", Method = "POST", Path = ProcessContractUrls.Execute(),
                },
                new BindingDefinition
                {
                    Operation = "state", Method = "GET", Path = ProcessContractUrls.ProcessStateTemplate(),
                }],
            Steps = [.. definition.Steps.Select(step => step with
            {
                Bindings = [.. step.Bindings, StepBinding(step.Id)],
            })],
        };
    }
}

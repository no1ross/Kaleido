using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Process.Http;

internal sealed class ProcessHttpRegistryBindingContributor : IProcessV1BindingContributor
{
    public ProcessDefinition Bind(ProcessDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        static BindingDefinition StepBinding(string id) => new()
        {
            Transport = "http",
            Operation = "execute",
            Http = new HttpBindingDefinition { Method = "POST", Path = ProcessContractUrls.ExecuteStep(id.ToLowerInvariant()) },
        };

        return definition with
        {
            Bindings = [.. definition.Bindings,
                new BindingDefinition
                {
                    Transport = "http", Operation = "execute",
                    Http = new HttpBindingDefinition { Method = "POST", Path = ProcessContractUrls.Execute() },
                },
                new BindingDefinition
                {
                    Transport = "http", Operation = "state",
                    Http = new HttpBindingDefinition { Method = "GET", Path = ProcessContractUrls.ProcessStateTemplate() },
                }],
            Steps = [.. definition.Steps.Select(step => step with
            {
                Bindings = [.. step.Bindings, StepBinding(step.Id)],
            })],
        };
    }
}

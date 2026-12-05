using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc.V1;
using Kaleido.Registry;

namespace Kaleido.Process.Grpc;

internal sealed class ProcessGrpcRegistryBindingContributor : IProcessV1BindingContributor
{
    private static readonly GrpcBindingDefinition Execute = new()
    {
        Service = KaleidoProcess.Descriptor.FullName,
        Method = KaleidoProcess.Descriptor.Methods.Single(method => string.Equals(method.Name, "Execute", StringComparison.Ordinal)).Name,
    };

    public ProcessDefinition Bind(ProcessDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        static BindingDefinition Binding() => new()
        {
            Transport = "grpc",
            Operation = "execute",
            Grpc = Execute,
        };
        return definition with
        {
            Bindings = [.. definition.Bindings, Binding()],
            Steps = [.. definition.Steps.Select(step => step with
            {
                Bindings = [.. step.Bindings, Binding()],
            })],
        };
    }
}

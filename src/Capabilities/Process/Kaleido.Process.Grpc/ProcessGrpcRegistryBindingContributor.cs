using Kaleido.Contracts.Registry.V1;
using Kaleido.Process.Grpc.V1;
using Kaleido.Registry;

namespace Kaleido.Process.Grpc;

internal sealed class ProcessGrpcRegistryBindingContributor : IProcessV1BindingContributor
{
    private static readonly GrpcBindingDefinition Execute = new()
    {
        Service = KaleidoProcess.Descriptor.FullName,
        Method = KaleidoProcess.Descriptor.Methods.Single(method => string.Equals(method.Name, "Execute", StringComparison.Ordinal)).Name,
    };

    private static readonly GrpcBindingDefinition State = new()
    {
        Service = KaleidoProcess.Descriptor.FullName,
        Method = KaleidoProcess.Descriptor.Methods.Single(method => string.Equals(method.Name, "GetState", StringComparison.Ordinal)).Name,
    };

    public ProcessDefinition Bind(ProcessDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        static BindingDefinition Binding(string operation, GrpcBindingDefinition grpc) => new()
        {
            Transport = "grpc",
            Operation = operation,
            Grpc = grpc,
        };
        return definition with
        {
            Bindings = [.. definition.Bindings, Binding("execute", Execute), Binding("state", State)],
            Steps = [.. definition.Steps.Select(step => step with
            {
                Bindings = [.. step.Bindings, Binding("execute", Execute)],
            })],
        };
    }
}

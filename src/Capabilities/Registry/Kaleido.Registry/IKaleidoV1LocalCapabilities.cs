using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal interface IKaleidoV1LocalCapabilities
{
    IReadOnlyList<ProcessDefinition> Processes() => [];

    IReadOnlyList<QueryableDefinition> Queryables() => [];
}

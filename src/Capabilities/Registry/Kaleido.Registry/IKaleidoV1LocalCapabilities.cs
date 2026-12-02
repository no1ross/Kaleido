using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal interface IKaleidoV1LocalCapabilities
{
    IReadOnlyList<ProcessDefinition> Processes() => [];

    IReadOnlyList<QueryableDefinition> Queryables() => [];
}

internal interface IProcessV1BindingContributor
{
    ProcessDefinition Bind(ProcessDefinition definition);
}

internal interface IQueryableV1BindingContributor
{
    QueryableDefinition Bind(QueryableDefinition definition);
}

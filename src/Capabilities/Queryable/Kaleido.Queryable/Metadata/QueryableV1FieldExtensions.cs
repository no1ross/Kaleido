using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Queryable.Metadata;

internal static class QueryableV1FieldExtensions
{
    public static ValueDefinition GetField(this QueryableDefinition source, string id) =>
        source.Fields.FirstOrDefault(field => string.Equals(field.Id, id, StringComparison.Ordinal))
        ?? throw new KaleidoValidationException(QueryableErrorCodes.InvalidField,
            $"Field '{id}' does not exist on query source '{source.Id}'.");
}

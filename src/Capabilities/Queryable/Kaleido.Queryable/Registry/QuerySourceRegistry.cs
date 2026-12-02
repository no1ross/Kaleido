using System.Collections.Frozen;
using Kaleido.Queryable.Metadata;

namespace Kaleido.Queryable.Registry;

internal interface IQuerySourceRegistry
{
    IReadOnlyCollection<QuerySourceRegistration> Registrations { get; }

    QuerySourceRegistration? Find(string name);

    QuerySourceRegistration? Find(Type sourceType);

    QuerySourceRegistration GetRegistration(string name);

    QuerySourceRegistration GetRegistration(Type sourceType);
}

/// <summary>
/// The discovered query sources — local and delegated — keyed by source type and by name
/// (the source's type name, case-insensitive).
/// </summary>
internal sealed class QuerySourceRegistry : IQuerySourceRegistry
{
    private readonly FrozenDictionary<string, QuerySourceRegistration> _byName;
    private readonly FrozenDictionary<Type, QuerySourceRegistration> _byType;

    public QuerySourceRegistry(IEnumerable<Type> localSourceTypes, IEnumerable<Type> delegatedSourceTypes)
    {
        ArgumentNullException.ThrowIfNull(localSourceTypes);
        ArgumentNullException.ThrowIfNull(delegatedSourceTypes);

        var registrations = localSourceTypes.Select(BuildLocalRegistration)
            .Concat(delegatedSourceTypes.Select(BuildDelegatedRegistration)).ToArray();
        Registrations = registrations;
        _byName = registrations.ToFrozenDictionary(x => x.SourceType.Name, StringComparer.OrdinalIgnoreCase);
        _byType = registrations.ToFrozenDictionary(x => x.SourceType);
    }

    public IReadOnlyCollection<QuerySourceRegistration> Registrations { get; }

    public QuerySourceRegistration? Find(string name)
    {
        _byName.TryGetValue(name, out var registration);
        return registration;
    }

    public QuerySourceRegistration? Find(Type sourceType)
    {
        _byType.TryGetValue(sourceType, out var registration);
        return registration;
    }

    public QuerySourceRegistration GetRegistration(string name) =>
        Find(name) ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Query source '{name}' is not registered.");

    public QuerySourceRegistration GetRegistration(Type sourceType) =>
        Find(sourceType) ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Query source type '{sourceType.FullName}' is not registered.");

    private static QuerySourceRegistration BuildLocalRegistration(Type sourceType)
    {
        ValidateAttribute(sourceType);
        var contextType = sourceType.GetLocalSourceMarkerInterfaces().Single().GenericTypeArguments[0];
        return new QuerySourceRegistration(sourceType, contextType, contextType,
            typeof(EmptyQueryViewParameters), QuerySourceKind.Local);
    }

    private static QuerySourceRegistration BuildDelegatedRegistration(Type sourceType)
    {
        ValidateAttribute(sourceType);
        var arguments = sourceType.GetDelegatedSourceInterfaces().Single().GenericTypeArguments;
        return new QuerySourceRegistration(sourceType, arguments[0], arguments[1], arguments[2], QuerySourceKind.Delegated);
    }

    private static void ValidateAttribute(Type sourceType)
    {
        if (!Attribute.IsDefined(sourceType, typeof(QuerySourceAttribute)))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.MissingAttribute,
                $"Query source '{sourceType.FullName}' must be decorated with [QuerySource].");
        }
    }
}

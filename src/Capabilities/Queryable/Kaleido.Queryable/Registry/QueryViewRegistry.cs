using System.Collections.Frozen;
using Kaleido.Queryable.Metadata;

namespace Kaleido.Queryable.Registry;

internal interface IQueryViewRegistry
{
    IReadOnlyCollection<QueryViewRegistration> Registrations { get; }

    QueryViewRegistration? Find(Type queryViewType);

    QueryViewRegistration GetRegistration(Type queryViewType);
}

/// <summary>
/// The discovered local query views, keyed by view type. View names are unique per source, not
/// per service, so views are not looked up by name here.
/// </summary>
internal sealed class QueryViewRegistry : IQueryViewRegistry
{
    private readonly FrozenDictionary<Type, QueryViewRegistration> _byType;

    public QueryViewRegistry(IEnumerable<Type> queryViewTypes)
    {
        ArgumentNullException.ThrowIfNull(queryViewTypes);

        var registrations = queryViewTypes.Select(BuildRegistration).ToArray();
        Registrations = registrations;
        _byType = registrations.ToFrozenDictionary(x => x.QueryViewType);
    }

    public IReadOnlyCollection<QueryViewRegistration> Registrations { get; }

    public QueryViewRegistration? Find(Type queryViewType)
    {
        _byType.TryGetValue(queryViewType, out var registration);
        return registration;
    }

    public QueryViewRegistration GetRegistration(Type queryViewType) =>
        Find(queryViewType) ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Query view '{queryViewType.FullName}' is not registered.");

    private static QueryViewRegistration BuildRegistration(Type queryViewType)
    {
        if (!Attribute.IsDefined(queryViewType, typeof(QueryViewAttribute)))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.MissingAttribute,
                $"Query view '{queryViewType.FullName}' must be decorated with [QueryView].");
        }

        // Generic arguments: source, query context, view, parameters.
        var arguments = queryViewType.GetViewInterfaces().Single().GenericTypeArguments;
        return new QueryViewRegistration(queryViewType, arguments[2], arguments[3], arguments[0], arguments[1]);
    }
}

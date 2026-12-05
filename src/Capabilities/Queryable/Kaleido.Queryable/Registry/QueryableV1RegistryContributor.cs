using System.Collections.ObjectModel;
using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Metadata;
using Kaleido.Registry;

namespace Kaleido.Queryable.Registry;

internal interface IQueryableV1Definitions : IRegistryV1ValueReader
{
    QueryableDefinition Source(Type sourceType);

    QueryableViewDefinition View(Type viewType);

    PropertyInfo Field(Type contextType, string fieldId);

    PropertyInfo Parameter(Type parametersType, string parameterId);
}

internal sealed class QueryableV1RegistryContributor : IKaleidoV1LocalCapabilities, IQueryableV1Definitions
{
    private readonly IReadOnlyList<QueryableDefinition> _definitions;
    private readonly Dictionary<Type, QueryableDefinition> _sources = [];
    private readonly Dictionary<Type, QueryableViewDefinition> _views = [];
    private readonly Dictionary<(Type Type, string Id), PropertyInfo> _members = [];

    public QueryableV1RegistryContributor(
        IQuerySourceRegistry sources,
        IQueryViewRegistry views,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector,
        AuthorizationMetadata defaultAuthorization)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(projector);
        ArgumentNullException.ThrowIfNull(defaultAuthorization);

        var registeredSources = sources.Registrations.ToArray();
        var registeredViews = views.Registrations.ToArray();
        if (registeredViews.Any(view => !registeredSources.Any(source =>
                source.SourceType == view.SourceType && source.Kind == QuerySourceKind.Local)))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                "Every query view must refer to a registered local source.");
        }

        _definitions = Build(registeredSources, registeredViews, service, projector, defaultAuthorization);
    }

    public IReadOnlyList<QueryableDefinition> Queryables() => _definitions;

    private ReadOnlyCollection<QueryableDefinition> Build(
        QuerySourceRegistration[] sources,
        QueryViewRegistration[] views,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector,
        AuthorizationMetadata defaultAuthorization)
    {
        var definitions = new List<QueryableDefinition>(sources.Length);
        foreach (var source in sources.OrderBy(x => x.SourceType.Name, StringComparer.OrdinalIgnoreCase))
        {
            var matchingViews = views.Where(view => view.SourceType == source.SourceType).ToArray();
            var definition = ToV1(source, matchingViews, service, projector, defaultAuthorization);
            definitions.Add(definition);
            _sources.Add(source.SourceType, definition);
            Bind(source.QueryContextType, definition.Fields);
            Bind(source.ParametersType, definition.Parameters);
            foreach (var view in matchingViews)
            {
                var published = definition.Views.Single(x => string.Equals(x.Id, view.QueryViewType.Name, StringComparison.OrdinalIgnoreCase));
                _views.Add(view.QueryViewType, published);
                Bind(view.ViewParametersType, published.Parameters);
            }
        }

        return Array.AsReadOnly(definitions.ToArray());
    }

    public QueryableDefinition Source(Type sourceType) => _sources.TryGetValue(sourceType, out var source)
        ? source
        : throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration, $"Queryable source '{sourceType}' has no V1 definition.");

    public QueryableViewDefinition View(Type viewType) => _views.TryGetValue(viewType, out var view)
        ? view
        : throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration, $"Queryable view '{viewType}' has no V1 definition.");

    public PropertyInfo Field(Type contextType, string fieldId) => Member(contextType, fieldId);

    public PropertyInfo Parameter(Type parametersType, string parameterId) => Member(parametersType, parameterId);

    public RegistryV1Value Read(object container, string memberId) =>
        new(Member(container.GetType(), memberId).GetValue(container), Supplied: true);

    private PropertyInfo Member(Type type, string id)
    {
        if (_members.TryGetValue((type, id), out var property))
        {
            return property;
        }

        var inherited = _members.Where(entry => string.Equals(entry.Key.Id, id, StringComparison.Ordinal) && entry.Key.Type.IsAssignableFrom(type))
            .Select(entry => entry.Value).Distinct().ToArray();
        return inherited.Length == 1
            ? inherited[0]
            : throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
                $"V1 field '{id}' has no unambiguous CLR binding on '{type.Name}'.");
    }

    private void Bind(Type type, IReadOnlyList<ValueDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            var matches = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => string.Equals(RegistryV1ValueProjector.Name(property.Name), definition.Id, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length != 1)
            {
                throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                    $"V1 field '{definition.Id}' needs one CLR member on '{type.Name}'.");
            }

            _members.TryAdd((type, definition.Id), matches[0]);
            BindShape(matches[0].PropertyType, definition.Schema);
        }
    }

    private void BindShape(Type type, ValueSchema schema)
    {
        if (schema.Type is "object" && schema.Properties is { } properties)
        {
            Bind(type, [.. properties.Values]);
        }
        else if (schema.Type is "array" && schema.Items is { } item)
        {
            var element = type.IsArray ? type.GetElementType() :
                type.GetInterfaces().Append(type)
                    .FirstOrDefault(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GenericTypeArguments[0];
            if (element is null)
            {
                throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                    $"V1 array schema needs a CLR sequence on '{type.Name}'.");
            }

            BindShape(element, item);
        }
        else if (schema.AdditionalProperties is { } value)
        {
            var map = type.GetInterfaces().Append(type).FirstOrDefault(x => x.IsGenericType &&
                x.GetGenericTypeDefinition() is { } generic &&
                (generic == typeof(IDictionary<,>) || generic == typeof(IReadOnlyDictionary<,>)));
            if (map is null)
            {
                throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                    $"V1 map schema needs a CLR dictionary on '{type.Name}'.");
            }

            BindShape(map.GenericTypeArguments[1], value);
        }
    }

    private static QueryableDefinition ToV1(
        QuerySourceRegistration source,
        IEnumerable<QueryViewRegistration> views,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector,
        AuthorizationMetadata defaultAuthorization)
    {
        var attribute = source.SourceType.GetCustomAttribute<QuerySourceAttribute>()
            ?? throw new KaleidoConfigurationException(QueryableErrorCodes.MissingAttribute,
                $"Query source '{source.SourceType.FullName}' must be decorated with [QuerySource].");
        var authorization = AuthorizationMetadata.ForType(source.SourceType, defaultAuthorization);
        return new QueryableDefinition
        {
            Id = source.SourceType.Name,
            DisplayName = attribute.DisplayName,
            Description = attribute.Description,
            DataSourceDescription = attribute.Source,
            Access = Access(authorization, service),
            Fields = [.. source.QueryContextType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => ToV1Field(property, projector))],
            Parameters = Parameters(source.ParametersType, projector),
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = projector.DescribeType(source.ResultType, "item").Schema },
            Paging = source.SourceType.ToSourcePaging(source.QueryContextType, attribute, source.Kind),
            Views = [.. views.OrderBy(view => view.QueryViewType.Name, StringComparer.OrdinalIgnoreCase)
                .Select(view => ToV1View(view, authorization, service, projector))],
        };
    }

    private static QueryableViewDefinition ToV1View(
        QueryViewRegistration view,
        AuthorizationMetadata sourceAuthorization,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector)
    {
        var attribute = view.QueryViewType.GetCustomAttribute<QueryViewAttribute>()
            ?? throw new KaleidoConfigurationException(QueryableErrorCodes.MissingAttribute,
                $"Query view '{view.QueryViewType.FullName}' must be decorated with [QueryView].");
        return new QueryableViewDefinition
        {
            Id = view.QueryViewType.Name,
            DisplayName = attribute.DisplayName,
            Description = attribute.Description,
            Access = Access(AuthorizationMetadata.ForType(view.QueryViewType, sourceAuthorization), service),
            Parameters = Parameters(view.ViewParametersType, projector),
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = projector.DescribeType(view.ViewType, "item").Schema },
            Paging = view.QueryViewType.ToViewPaging(view.QueryContextType, attribute),
        };
    }

    private static IReadOnlyList<ValueDefinition> Parameters(Type type, IRegistryV1ValueProjector projector) =>
        type == typeof(EmptyQueryViewParameters) ? [] :
            [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(projector.Describe)];

    private static ValueDefinition ToV1Field(PropertyInfo property, IRegistryV1ValueProjector projector)
    {
        var value = projector.Describe(property);
        var filter = property.GetCustomAttribute<FilterableAttribute>();
        var search = property.GetCustomAttribute<SearchableAttribute>();
        var sort = property.GetCustomAttribute<SortableAttribute>();
        if (filter is null && search is null && sort is null)
        {
            return value;
        }

        return value with
        {
            Capabilities = new FieldCapabilities
            {
                Filter = filter is null ? null : new FilterCapability
                {
                    Operators = [.. property.ValidateFilterOperators(filter.Operators).Select(OperatorToken)],
                },
                Search = search is null ? null : new SearchCapability
                {
                    Priority = search.Priority,
                    Match = MatchToken(search.MatchMode),
                },
                Sort = sort is null ? null : new SortCapability { Directions = ["ascending", "descending"] },
            },
        };
    }

    private static AccessDefinition Access(AuthorizationMetadata authorization, KaleidoServiceOptions service)
    {
        var requirements = new List<AccessRequirement>();
        if (authorization.Roles.Count > 0)
        {
            requirements.Add(new AccessRequirement { Type = "role", Values = authorization.Roles, Match = "any" });
        }

        if (!string.IsNullOrWhiteSpace(authorization.Policy))
        {
            requirements.Add(new AccessRequirement
            {
                Type = "policy-reference",
                Namespace = service.ServiceName,
                Values = [authorization.Policy],
                Match = "all",
            });
        }

        return new AccessDefinition
        {
            Mode = authorization.AllowAnonymous ? "anonymous" : requirements.Count > 0 ? "restricted" : "unspecified",
            Requirements = requirements,
        };
    }

    internal static string OperatorToken(FilterOperator op) => op switch
    {
        FilterOperator.Equals => "equals",
        FilterOperator.NotEquals => "notEquals",
        FilterOperator.GreaterThan => "greaterThan",
        FilterOperator.LessThan => "lessThan",
        FilterOperator.GreaterThanOrEqual => "greaterThanOrEqual",
        FilterOperator.LessThanOrEqual => "lessThanOrEqual",
        FilterOperator.Contains => "contains",
        FilterOperator.NotContains => "notContains",
        FilterOperator.StartsWith => "startsWith",
        FilterOperator.EndsWith => "endsWith",
        FilterOperator.In => "in",
        FilterOperator.NotIn => "notIn",
        FilterOperator.Between => "between",
        FilterOperator.NotBetween => "notBetween",
        FilterOperator.IsNull => "isNull",
        FilterOperator.IsNotNull => "isNotNull",
        FilterOperator.IsTrue => "isTrue",
        FilterOperator.IsFalse => "isFalse",
        _ => throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
            $"Filter operator '{op}' has no Registry V1 token."),
    };

    private static string MatchToken(MatchMode mode) => mode switch
    {
        MatchMode.Exact => "exact",
        MatchMode.StartsWith => "startsWith",
        MatchMode.EndsWith => "endsWith",
        MatchMode.Contains => "contains",
        _ => throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
            $"Search mode '{mode}' has no Registry V1 token."),
    };
}

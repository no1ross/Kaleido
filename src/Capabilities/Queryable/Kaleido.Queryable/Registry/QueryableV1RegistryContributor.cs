using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable.Metadata;
using Kaleido.Registry;

namespace Kaleido.Queryable.Registry;

internal sealed class QueryableV1RegistryContributor : IKaleidoV1LocalCapabilities
{
    private readonly IReadOnlyList<QueryableDefinition> _definitions;

    public QueryableV1RegistryContributor(
        IQuerySourceRegistry sources,
        IQueryViewRegistry views,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(projector);

        var registeredSources = sources.Registrations.ToArray();
        var registeredViews = views.Registrations.ToArray();
        if (registeredViews.Any(view => !registeredSources.Any(source =>
                source.SourceType == view.SourceType && source.Metadata.Kind == QuerySourceKind.Local)))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                "Every query view must refer to a registered local source.");
        }

        _definitions = Array.AsReadOnly(registeredSources
            .OrderBy(source => source.Metadata.Name, StringComparer.OrdinalIgnoreCase)
            .Select(source => ToV1(source, registeredViews.Where(view => view.SourceType == source.SourceType), service, projector))
            .ToArray());
    }

    public IReadOnlyList<QueryableDefinition> Queryables() => _definitions;

    private static QueryableDefinition ToV1(
        QuerySourceRegistration source,
        IEnumerable<QueryViewRegistration> views,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector)
    {
        var metadata = source.Metadata;
        return new QueryableDefinition
        {
            Id = metadata.Name,
            DisplayName = metadata.DisplayName,
            Description = metadata.Description,
            DataSourceDescription = metadata.Source,
            Access = Access(metadata.Authorization, service),
            Fields = [.. metadata.Fields.Select(field => ToV1Field(field, source.QueryContextType, projector))],
            Parameters = Parameters(source.ParametersType, metadata.Parameters, projector),
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = projector.DescribeType(source.ResultType, "item").Schema },
            Paging = Paging(metadata.Pageable),
            Views = [.. views.OrderBy(view => view.Metadata.Name, StringComparer.OrdinalIgnoreCase)
                .Select(view => ToV1View(view, metadata.Authorization, service, projector))],
        };
    }

    private static QueryableViewDefinition ToV1View(
        QueryViewRegistration view,
        AuthorizationMetadata sourceAuthorization,
        KaleidoServiceOptions service,
        IRegistryV1ValueProjector projector)
    {
        var metadata = view.Metadata;
        return new QueryableViewDefinition
        {
            Id = metadata.Name,
            DisplayName = metadata.DisplayName,
            Description = metadata.Description,
            Access = Access(metadata.Authorization ?? sourceAuthorization, service),
            Parameters = Parameters(view.ViewParametersType, metadata.Parameters ?? [], projector),
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = projector.DescribeType(view.ViewType, "item").Schema },
            Paging = Paging(metadata.Pageable),
        };
    }

    private static IReadOnlyList<ValueDefinition> Parameters(
        Type type,
        IReadOnlyList<QueryParameterMetadata> parameters,
        IRegistryV1ValueProjector projector) =>
        [.. parameters.Select(parameter => projector.Describe(Property(type, parameter.Name)))];

    private static ValueDefinition ToV1Field(FieldMetadata field, Type contextType, IRegistryV1ValueProjector projector)
    {
        var value = projector.Describe(Property(contextType, field.Name));
        if (!field.IsFilterable && !field.IsSearchable && !field.IsSortable)
        {
            return value;
        }

        if (field.IsSearchable && (field.SearchPriority is null || field.MatchMode is null))
        {
            throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
                $"Searchable field '{field.Name}' must declare a priority and match mode.");
        }

        return value with
        {
            Capabilities = new FieldCapabilities
            {
                Filter = field.IsFilterable ? new FilterCapability { Operators = [.. field.FilterOperators.Select(OperatorToken)] } : null,
                Search = field.IsSearchable ? new SearchCapability
                {
                    Priority = field.SearchPriority.GetValueOrDefault(),
                    Match = MatchToken(field.MatchMode.GetValueOrDefault()),
                } : null,
                Sort = field.IsSortable ? new SortCapability { Directions = ["ascending", "descending"] } : null,
            },
        };
    }

    private static PropertyInfo Property(Type type, string name) =>
        type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
        ?? throw new KaleidoConfigurationException(QueryableErrorCodes.InvalidRegistration,
            $"Queryable field '{name}' is not a property of '{type}'.");

    private static PagingDefinition? Paging(PageableMetadata? paging) => paging is null ? null : new PagingDefinition
    {
        DefaultPageSize = paging.DefaultSize,
        MaximumPageSize = paging.MaxSize,
        DefaultSort = paging.DefaultSortField is { } name
            ? [new SortDefinition { Field = RegistryV1ValueProjector.Name(name), Direction = "ascending" }]
            : [],
    };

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

    private static string OperatorToken(FilterOperator op) => op switch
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

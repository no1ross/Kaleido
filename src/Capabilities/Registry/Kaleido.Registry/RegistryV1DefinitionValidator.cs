using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Registry;

internal interface IRegistryV1DefinitionValidator
{
    void Validate(ServiceDefinition service);
}

internal sealed class RegistryV1DefinitionValidator : IRegistryV1DefinitionValidator
{
    public void Validate(ServiceDefinition service)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (service.Id is null || !KaleidoServiceOptions.IsValidServiceName(service.Id.Name) ||
            !KaleidoServiceOptions.IsValidServiceVersion(service.Id.Version) || service.Availability is null ||
            service.Availability.Status is not (RegistryAvailabilityNames.NotReported or RegistryAvailabilityNames.Available or
                RegistryAvailabilityNames.Degraded or RegistryAvailabilityNames.Unknown or RegistryAvailabilityNames.Unavailable) ||
            service.Processes is null || service.Queryables is null)
        {
            throw Invalid("A local Registry service must have an identity, availability and capability collections.");
        }

        CheckIds(service.Processes.Select(x => x.Id), "process");
        CheckIds(service.Queryables.Select(x => x.Id), "queryable");
        foreach (var process in service.Processes)
        {
            Validate(process);
        }

        foreach (var queryable in service.Queryables)
        {
            Validate(queryable);
        }
    }

    private static void Validate(ProcessDefinition process)
    {
        if (process.Steps is null || process.InitialSteps is null)
        {
            throw Invalid($"Process '{process.Id}' must define its steps and initial step IDs.");
        }

        CheckIds(process.Steps.Select(x => x.Id), $"step of process '{process.Id}'");
        CheckIds(process.InitialSteps, $"initial step of process '{process.Id}'");
        var steps = process.Steps.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var initial in process.InitialSteps)
        {
            CheckStep(initial, steps, process.Id);
        }

        foreach (var step in process.Steps)
        {
            ValidateStep(step, process, steps);
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in process.Steps)
        {
            VisitStep(step.Id, steps, visited, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void ValidateStep(StepDefinition step, ProcessDefinition process, Dictionary<string, StepDefinition> steps)
    {
        if (step.Availability is null || step.Behavior is null ||
            step.Behavior.Purpose is not (StepPurposeNames.Operation or StepPurposeNames.Information) ||
            step.Inputs is null || step.Availability.DependsOn is null ||
            step.Availability.AvailableAfter is null || step.Availability.AvailableUntil is null)
        {
            throw Invalid($"Step '{step.Id}' on process '{process.Id}' is not a complete V1 definition.");
        }

        if (string.Equals(step.Behavior.Purpose, StepPurposeNames.Information, StringComparison.Ordinal) &&
            (step.Inputs.Count > 0 || process.InitialSteps.Contains(step.Id, StringComparer.OrdinalIgnoreCase)))
        {
            throw Invalid($"Information step '{step.Id}' must not declare inputs or begin a process.");
        }

        CheckIds(step.Availability.DependsOn, $"dependency of step '{step.Id}'");
        CheckIds(step.Availability.AvailableAfter, $"availability predecessor of step '{step.Id}'");
        CheckIds(step.Availability.AvailableUntil, $"availability limit of step '{step.Id}'");
        foreach (var related in step.Availability.DependsOn.Concat(step.Availability.AvailableAfter).Concat(step.Availability.AvailableUntil))
        {
            CheckStep(related, steps, process.Id);
        }

        ValidateAccess(step.Access);
        ValidateValues(step.Inputs, $"inputs of step '{step.Id}'");
        if (step.Result is not null)
        {
            ValidateValue(step.Result);
        }
    }

    private static void VisitStep(
        string id,
        Dictionary<string, StepDefinition> steps,
        HashSet<string> visited,
        HashSet<string> active)
    {
        if (!active.Add(id))
        {
            throw Invalid($"Step '{id}' has a circular prerequisite.");
        }

        if (visited.Add(id))
        {
            var step = steps[id];
            foreach (var predecessor in step.Availability.DependsOn.Concat(step.Availability.AvailableAfter))
            {
                VisitStep(predecessor, steps, visited, active);
            }
        }

        active.Remove(id);
    }

    private static void Validate(QueryableDefinition queryable)
    {
        if (queryable.Fields is null || queryable.Parameters is null || queryable.Views is null)
        {
            throw Invalid($"Queryable '{queryable.Id}' must define its fields, parameters and views.");
        }

        ValidateAccess(queryable.Access);
        ValidateFields(queryable.Fields, queryable.Id);
        ValidateValues(queryable.Parameters, $"parameters of queryable '{queryable.Id}'");
        if (queryable.Result is not null)
        {
            ValidateSchema(queryable.Result.ItemSchema, new HashSet<ValueSchema>(ReferenceEqualityComparer.Instance));
        }

        ValidatePaging(queryable.Paging, queryable.Fields);
        CheckIds(queryable.Views.Select(x => x.Id), $"view of queryable '{queryable.Id}'");
        foreach (var view in queryable.Views)
        {
            if (view.Result is null || view.Parameters is null)
            {
                throw Invalid($"View '{view.Id}' of queryable '{queryable.Id}' needs a result and parameters.");
            }

            ValidateSchema(view.Result.ItemSchema, new HashSet<ValueSchema>(ReferenceEqualityComparer.Instance));
            ValidateAccess(view.Access);
            ValidateValues(view.Parameters, $"parameters of view '{view.Id}'");
            ValidatePaging(view.Paging, queryable.Fields);
        }
    }

    private static void ValidateFields(IReadOnlyList<ValueDefinition> fields, string queryable)
    {
        ValidateValues(fields, $"fields of queryable '{queryable}'");
        foreach (var field in fields)
        {
            if (field.Capabilities is not { } capabilities)
            {
                continue;
            }

            if (capabilities.Filter is { } filter &&
                (filter.Operators is null || filter.Operators.Count == 0 ||
                 filter.Operators.Any(x => !SupportedOperator(x)) ||
                 filter.Operators.ToHashSet(StringComparer.OrdinalIgnoreCase).Count != filter.Operators.Count))
            {
                throw Invalid($"Field '{field.Id}' advertises invalid filter operators.");
            }

            if (capabilities.Search is { } search &&
                (field.Schema.Type is not "string" || search.Match is not ("exact" or "startsWith" or "endsWith" or "contains")))
            {
                throw Invalid($"Field '{field.Id}' advertises invalid search settings.");
            }

            if (capabilities.Sort is { } sort &&
                (sort.Directions is null || sort.Directions.Count == 0 ||
                 sort.Directions.Any(x => x is not ("ascending" or "descending")) ||
                 sort.Directions.ToHashSet(StringComparer.OrdinalIgnoreCase).Count != sort.Directions.Count))
            {
                throw Invalid($"Field '{field.Id}' advertises invalid sort directions.");
            }
        }
    }

    private static readonly HashSet<string> SupportedOperators = new(StringComparer.Ordinal)
    {
        "equals", "notEquals", "greaterThan", "lessThan", "greaterThanOrEqual", "lessThanOrEqual",
        "contains", "notContains", "startsWith", "endsWith", "in", "notIn", "between", "notBetween",
        "isNull", "isNotNull", "isTrue", "isFalse",
    };

    private static bool SupportedOperator(string op) => SupportedOperators.Contains(op);

    private static void ValidateAccess(AccessDefinition? access)
    {
        if (access is null)
        {
            return;
        }

        if (access.Mode is not ("unspecified" or "anonymous" or "authenticated" or "restricted") ||
            access.Requirements is null ||
            (access.Mode is "restricted" && access.Requirements.Count == 0) ||
            (access.Mode is not "restricted" && access.Requirements.Count > 0))
        {
            throw Invalid("Published access must have a recognized mode and matching requirements.");
        }

        foreach (var requirement in access.Requirements)
        {
            if (requirement.Type is not ("role" or "policy-reference") ||
                requirement.Match is not ("any" or "all") ||
                requirement.Values is not { Count: > 0 } ||
                requirement.Values.Any(string.IsNullOrWhiteSpace) ||
                (requirement.Type is "policy-reference") != !string.IsNullOrWhiteSpace(requirement.Namespace))
            {
                throw Invalid("Published access contains an invalid role or policy requirement.");
            }
        }
    }

    private static void ValidatePaging(PagingDefinition? paging, IReadOnlyList<ValueDefinition> fields)
    {
        if (paging is null)
        {
            return;
        }

        if (paging.DefaultPageSize <= 0 || paging.MaximumPageSize < paging.DefaultPageSize || paging.DefaultSort is null)
        {
            throw Invalid("Paging requires valid positive page sizes and default sort entries.");
        }

        foreach (var sort in paging.DefaultSort)
        {
            var field = fields.FirstOrDefault(x => string.Equals(x.Id, sort.Field, StringComparison.OrdinalIgnoreCase));
            if (field?.Capabilities?.Sort?.Directions.Contains(sort.Direction, StringComparer.OrdinalIgnoreCase) != true)
            {
                throw Invalid($"Default sort field '{sort.Field}' must advertise direction '{sort.Direction}'.");
            }
        }
    }

    private static void ValidateValues(IReadOnlyList<ValueDefinition> values, string scope)
    {
        CheckIds(values.Select(x => x.Id), scope);
        foreach (var value in values)
        {
            ValidateValue(value, input: true);
        }
    }

    private static void ValidateValue(ValueDefinition value, HashSet<ValueSchema>? path = null, bool input = false)
    {
        if (value.Presence is null)
        {
            throw Invalid($"Value '{value.Id}' must declare its presence.");
        }

        ValidateSchema(value.Schema, path ?? new HashSet<ValueSchema>(ReferenceEqualityComparer.Instance));
        if (!value.Presence.Nullable && value.Schema.AllowedValues.Any(choice => choice.Kind is "null"))
        {
            throw Invalid($"Non-nullable value '{value.Id}' cannot offer null as an accepted value.");
        }

        if (value.ItemType is { } itemType && (!input || !(itemType switch
        {
            "text" or "longText" => value.Schema.Type is "string" && value.Schema.Format is null,
            "boolean" => value.Schema.Type is "boolean",
            "wholeNumber" => value.Schema.Type is "integer",
            "number" => value.Schema.Type is "number",
            "date" => value.Schema.Type is "string" && value.Schema.Format is "date",
            "dateTime" => value.Schema.Type is "string" && value.Schema.Format is "date-time",
            "choice" => (value.Schema.Type is "string" or "integer" or "number" or "boolean") &&
                value.ValueSource is { Kind: "lookup", Lookup: not null },
            _ => false,
        })))
        {
            throw Invalid($"Value '{value.Id}' has an unsupported item type or one that does not match its input schema and source.");
        }
    }

    private static void ValidateSchema(ValueSchema? schema, HashSet<ValueSchema> path)
    {
        if (schema is null || !path.Add(schema))
        {
            throw Invalid("Value schemas must be finite and non-null.");
        }

        try
        {
            ValidateConstraints(schema);
            ValidateSchemaKind(schema, path);
        }
        finally
        {
            path.Remove(schema);
        }
    }

    private static void ValidateConstraints(ValueSchema schema)
    {
        if (schema.MinLength is < 0 || schema.MaxLength is < 0 || schema.MinItems is < 0 || schema.MaxItems is < 0 ||
            schema.MinLength > schema.MaxLength || schema.MinItems > schema.MaxItems ||
            schema.AllowedValues is null || schema.DeniedValues is null)
        {
            throw Invalid("Value constraints must have valid bounds and choice collections.");
        }

        if (schema.Pattern is not null)
        {
            throw Invalid("A Registry V1 pattern needs an equivalent typed runtime evaluator before publication.");
        }

        if (schema.Minimum is not null || schema.Maximum is not null ||
            schema.ExclusiveMinimum is not null || schema.ExclusiveMaximum is not null)
        {
            ValidateNumericBounds(schema);
        }

        foreach (var choice in schema.AllowedValues.Concat(schema.DeniedValues))
        {
            ValidateChoice(choice, schema.Type, schema.Nullable);
        }
    }

    private static void ValidateSchemaKind(ValueSchema schema, HashSet<ValueSchema> path)
    {
        var text = schema.MinLength is not null || schema.MaxLength is not null || schema.Pattern is not null;
        var numeric = schema.Minimum is not null || schema.Maximum is not null ||
            schema.ExclusiveMinimum is not null || schema.ExclusiveMaximum is not null;
        var array = schema.MinItems is not null || schema.MaxItems is not null;
        var choices = schema.AllowedValues.Count > 0 || schema.DeniedValues.Count > 0;
        var shape = schema.Items is not null || schema.Properties is not null || schema.AdditionalProperties is not null;

        switch (schema.Type)
        {
            case "string" when !numeric && !array && !shape:
            case "boolean" when !text && !numeric && !array && !shape:
            case "integer" or "number" when !text && !array && !shape:
            case "binary" when !text && !numeric && !array && !shape && !choices:
                break;
            case "array" when schema.Items is not null && !text && !numeric && schema.Properties is null && schema.AdditionalProperties is null && !choices:
                ValidateSchema(schema.Items, path);
                break;
            case "object" when !text && !numeric && !array && schema.Items is null && !choices && (schema.Properties is { Count: > 0 } || schema.AdditionalProperties is not null):
                ValidateObject(schema, path);
                break;
            default:
                throw Invalid($"Value schema type '{schema.Type}' has invalid V1 constraints or an incomplete shape.");
        }
    }

    private static void ValidateObject(ValueSchema schema, HashSet<ValueSchema> path)
    {
        if (schema.Properties is not null)
        {
            foreach (var (key, property) in schema.Properties)
            {
                if (!string.Equals(key, property.Id, StringComparison.Ordinal))
                {
                    throw Invalid($"Object property key '{key}' must match its V1 ID.");
                }

                ValidateValue(property, path);
            }
        }

        if (schema.AdditionalProperties is not null)
        {
            ValidateSchema(schema.AdditionalProperties, path);
        }
    }

    private static void ValidateNumericBounds(ValueSchema schema)
    {
        if (schema.ExclusiveMinimum == decimal.MaxValue || schema.ExclusiveMaximum == decimal.MinValue)
        {
            throw Invalid("Numeric bounds leave no accepted value.");
        }

        var lower = schema.Minimum is { } minimum &&
            (schema.ExclusiveMinimum is null || minimum > schema.ExclusiveMinimum)
                ? (Value: minimum, Exclusive: false)
                : schema.ExclusiveMinimum is { } exclusiveMinimum
                    ? (Value: exclusiveMinimum, Exclusive: true)
                    : ((decimal Value, bool Exclusive)?)null;
        var upper = schema.Maximum is { } maximum &&
            (schema.ExclusiveMaximum is null || maximum < schema.ExclusiveMaximum)
                ? (Value: maximum, Exclusive: false)
                : schema.ExclusiveMaximum is { } exclusiveMaximum
                    ? (Value: exclusiveMaximum, Exclusive: true)
                    : ((decimal Value, bool Exclusive)?)null;

        if (lower is not { } low || upper is not { } high)
        {
            return;
        }

        if (low.Value > high.Value ||
            (low.Value == high.Value && (low.Exclusive || high.Exclusive)))
        {
            throw Invalid("Numeric bounds leave no accepted value.");
        }

        if (schema.Type is not "integer")
        {
            return;
        }

        var first = decimal.Ceiling(low.Value);
        var last = decimal.Floor(high.Value);
        if (first == low.Value && low.Exclusive)
        {
            first++;
        }

        if (last == high.Value && high.Exclusive)
        {
            last--;
        }

        if (first > last)
        {
            throw Invalid("Integer bounds leave no accepted value.");
        }
    }

    private static void ValidateChoice(AllowedValueDefinition choice, string type, bool? nullable)
    {
        var valid = (type, choice.Kind) switch
        {
            ("string", "string") => choice.StringValue is not null && choice.NumericValue is null && choice.BooleanValue is null,
            ("integer", "integer") => choice.NumericValue is { } number && decimal.Truncate(number) == number && choice.StringValue is null && choice.BooleanValue is null,
            ("number", "number" or "integer") => choice.NumericValue is not null && choice.StringValue is null && choice.BooleanValue is null,
            ("boolean", "boolean") => choice.BooleanValue is not null && choice.StringValue is null && choice.NumericValue is null,
            ("string" or "integer" or "number" or "boolean", "null") => choice.StringValue is null && choice.NumericValue is null && choice.BooleanValue is null && nullable != false,
            _ => false,
        };
        if (!valid)
        {
            throw Invalid($"Choice '{choice.Kind}' is not a valid value for schema type '{type}'.");
        }
    }

    private static void CheckStep(string id, Dictionary<string, StepDefinition> steps, string process)
    {
        if (string.IsNullOrWhiteSpace(id) || !steps.ContainsKey(id))
        {
            throw Invalid($"Step reference '{id}' on process '{process}' must identify a published step.");
        }
    }

    private static void CheckIds(IEnumerable<string> ids, string scope)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                throw Invalid($"Each {scope} must have a unique, nonempty V1 ID.");
            }
        }
    }

    private static KaleidoConfigurationException Invalid(string reason) =>
        new(RegistryErrorCodes.InvalidRegistration, reason);
}

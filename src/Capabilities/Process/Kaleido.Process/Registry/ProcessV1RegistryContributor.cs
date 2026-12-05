using System.Collections.ObjectModel;
using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Registry;

internal interface IProcessV1Definitions : IRegistryV1ValueReader
{
    ProcessDefinition Process();

    StepDefinition Step(Type stepType);

    StepDefinition? Find(string id);

    StepDefinition? Find(Type stepType);

    PropertyInfo Input(Type stepType, string id);
}

internal sealed partial class ProcessV1RegistryContributor : IKaleidoV1LocalCapabilities, IProcessV1Definitions
{
    private readonly ProcessDefinition _process;
    private readonly ReadOnlyCollection<ProcessDefinition> _definitions;
    private readonly Dictionary<Type, StepDefinition> _steps = [];
    private readonly Dictionary<string, StepDefinition> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Type Type, string Id), PropertyInfo> _members = [];

    public ProcessV1RegistryContributor(
        IProcessorStepRegistry steps,
        KaleidoServiceOptions service,
        KaleidoProcessOptions options,
        IRegistryV1ValueProjector projector,
        ILogger<ProcessV1RegistryContributor> logger)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(projector);
        ArgumentNullException.ThrowIfNull(logger);

        _process = Build(steps.Registrations, service, options, projector);
        _definitions = Array.AsReadOnly(new[] { _process });
        LogRegistryBuilt(logger, service.ServiceName, _process.Steps.Count, _process.InitialSteps.Count);
    }

    public IReadOnlyList<ProcessDefinition> Processes() => _definitions;

    public ProcessDefinition Process() => _process;

    public StepDefinition Step(Type stepType) => _steps.TryGetValue(stepType, out var definition)
        ? definition
        : throw new KaleidoFrameworkException(FrameworkErrorCodes.MissingRegistration,
            $"Process step '{stepType}' has no Registry V1 definition.");

    public StepDefinition? Find(string id) => _byName.GetValueOrDefault(id);

    public StepDefinition? Find(Type stepType) => _steps.GetValueOrDefault(stepType);

    public PropertyInfo Input(Type stepType, string id) => Member(stepType, id);

    public RegistryV1Value Read(object container, string memberId) =>
        new(Member(container.GetType(), memberId).GetValue(container), Supplied: true);

    private ProcessDefinition Build(
        IReadOnlyCollection<ProcessStepRegistration> registrations,
        KaleidoServiceOptions service,
        KaleidoProcessOptions options,
        IRegistryV1ValueProjector projector)
    {
        var steps = new List<StepDefinition>(registrations.Count);
        foreach (var registration in registrations.OrderBy(x => x.StepType.Name, StringComparer.OrdinalIgnoreCase))
        {
            var definition = ToV1Step(registration, service, options, projector);
            steps.Add(definition);
            _steps.Add(registration.StepType, definition);
            _byName.Add(definition.Id, definition);
            Bind(registration.StepType, definition.Inputs);
        }

        return new ProcessDefinition
        {
            Id = service.ServiceName,
            DisplayName = service.DisplayName,
            Description = service.Description,
            EntryPoint = options.IsEntryProcessor,
            InitialSteps = [.. steps.Where(step => step.Behavior.Purpose is not "information" &&
                    step.Availability.DependsOn.Count == 0 && step.Availability.AvailableAfter.Count == 0)
                .Select(step => step.Id)],
            Steps = steps,
        };
    }

    private static StepDefinition ToV1Step(
        ProcessStepRegistration step,
        KaleidoServiceOptions service,
        KaleidoProcessOptions options,
        IRegistryV1ValueProjector projector)
    {
        var attribute = step.StepType.GetCustomAttribute<ProcessStepAttribute>()
            ?? throw new KaleidoConfigurationException(ProcessorErrorCodes.MissingAttribute,
                $"Process step '{step.StepType.Name}' is missing ProcessStepAttribute.");
        return new StepDefinition
        {
            Id = step.StepType.Name,
            DisplayName = attribute.DisplayName,
            Description = attribute.Description,
            Availability = new StepAvailabilityDefinition
            {
                DependsOn = Relationships(step.StepType, typeof(DependsOnAttribute<>)),
                AvailableAfter = Relationships(step.StepType, typeof(AvailableAfterAttribute<>)),
                AvailableUntil = Relationships(step.StepType, typeof(AvailableUntilAttribute<>)),
            },
            Behavior = new StepBehaviorDefinition
            {
                Purpose = typeof(IInformationStep).IsAssignableFrom(step.StepType) ? "information" : "operation",
                Repeatable = step.StepType.IsDefined(typeof(RepeatableAttribute)),
                Destructive = attribute.Destructive,
                External = attribute.External,
                RequiresConfirmation = attribute.RequiresConfirmation,
            },
            Access = Access(AuthorizationMetadata.ForType(step.StepType,
                options.DefaultAuthorization ?? AuthorizationMetadata.Unspecified), service),
            Inputs = typeof(IInformationStep).IsAssignableFrom(step.StepType) ? [] :
                ToInputs(step.StepType, projector),
            Result = step.StepResultType is { } result ? projector.DescribeType(result, "result") : null,
        };
    }

    private static string[] Relationships(Type type, Type attributeDefinition) =>
        [.. type.GetCustomAttributes(inherit: false)
            .Where(attribute => attribute.GetType().IsGenericType &&
                attribute.GetType().GetGenericTypeDefinition() == attributeDefinition)
            .OfType<IStepRelationshipAttribute>()
            .Select(attribute => attribute.StepType.Name)
            .Order(StringComparer.OrdinalIgnoreCase)];

    private static ValueDefinition[] ToInputs(Type type, IRegistryV1ValueProjector projector)
    {
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var groups = properties.Select(property => property.GetCustomAttribute<LookupAttribute>())
            .OfType<LookupAttribute>().GroupBy(LookupGroup, StringComparer.Ordinal).ToArray();
        foreach (var group in groups)
        {
            var first = group.First();
            if (group.Skip(1).Any(lookup => !string.Equals(lookup.ServiceName, first.ServiceName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(lookup.ServiceVersion, first.ServiceVersion, StringComparison.Ordinal)
                || !string.Equals(lookup.Source, first.Source, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(lookup.View, first.View, StringComparison.OrdinalIgnoreCase)))
            {
                throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                    $"Lookup group '{group.Key}' on step '{type.Name}' must refer to one query on one service version.");
            }
        }

        var displays = groups.ToDictionary(group => group.Key,
            group => (IReadOnlyList<string>)group.SelectMany(lookup => lookup.Display)
                .Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        return [.. properties.Select(property => ToV1Field(property, projector, displays))];
    }

    private static ValueDefinition ToV1Field(
        PropertyInfo property,
        IRegistryV1ValueProjector projector,
        Dictionary<string, IReadOnlyList<string>> displays)
    {
        var value = projector.Describe(property);
        var lookup = property.GetCustomAttribute<LookupAttribute>();
        if (lookup is null)
        {
            return value;
        }

        return value with
        {
            ValueSource = new ValueSourceDefinition
            {
                Kind = "lookup",
                Lookup = new LookupSourceDefinition
                {
                    Service = new ServiceReference { Name = lookup.ServiceName, Version = lookup.ServiceVersion },
                    Queryable = lookup.Source,
                    View = string.IsNullOrWhiteSpace(lookup.View) ? null : lookup.View,
                    ValueField = RegistryV1ValueProjector.Name(lookup.Field),
                    DisplayFields = [.. displays[LookupGroup(lookup)].Select(RegistryV1ValueProjector.Name)],
                    Group = LookupGroup(lookup),
                },
            },
        };
    }

    private static string LookupGroup(LookupAttribute lookup) =>
        !string.IsNullOrWhiteSpace(lookup.Group) ? lookup.Group :
            string.IsNullOrWhiteSpace(lookup.View)
                ? $"{lookup.ServiceName}@{lookup.ServiceVersion}:{lookup.Source}"
                : $"{lookup.ServiceName}@{lookup.ServiceVersion}:{lookup.Source}:{lookup.View}";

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

    private PropertyInfo Member(Type type, string id)
    {
        if (_members.TryGetValue((type, id), out var property))
        {
            return property;
        }

        var inherited = _members.Where(entry => string.Equals(entry.Key.Id, id, StringComparison.Ordinal) &&
                entry.Key.Type.IsAssignableFrom(type))
            .Select(entry => entry.Value).Distinct().ToArray();
        return inherited.Length == 1
            ? inherited[0]
            : throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
                $"V1 input '{id}' has no unambiguous CLR binding on '{type.Name}'.");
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
                throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                    $"V1 input '{definition.Id}' needs one CLR member on '{type.Name}'.");
            }

            _members.TryAdd((type, definition.Id), matches[0]);
            BindShape(matches[0].PropertyType, definition.Schema);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Process registry built for processor {ServiceName} with {StepCount} steps ({InitialCount} initial).")]
    private static partial void LogRegistryBuilt(ILogger logger, string serviceName, int stepCount, int initialCount);

    private void BindShape(Type type, ValueSchema schema)
    {
        if (schema.Type is "object" && schema.Properties is { } properties)
        {
            Bind(type, [.. properties.Values]);
        }
        else if (schema.Type is "array" && schema.Items is { } item)
        {
            Type? element = null;
            if (type != typeof(string))
            {
                element = type.IsArray ? type.GetElementType() : type.GetInterfaces().Append(type)
                    .FirstOrDefault(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GenericTypeArguments[0];
            }

            if (element is null)
            {
                throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                    $"V1 array schema needs a CLR sequence on '{type.Name}'.");
            }

            BindShape(element, item);
        }
        else if (schema.AdditionalProperties is { } value)
        {
            var map = type.GetInterfaces().Append(type).FirstOrDefault(candidate => candidate.IsGenericType &&
                candidate.GetGenericTypeDefinition() is { } generic &&
                (generic == typeof(IDictionary<,>) || generic == typeof(IReadOnlyDictionary<,>)));
            if (map is null)
            {
                throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                    $"V1 map schema needs a CLR dictionary on '{type.Name}'.");
            }

            BindShape(map.GenericTypeArguments[1], value);
        }
    }
}

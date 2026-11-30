namespace Kaleido.Process.Registry;

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

internal sealed partial record ProcessStepRegistration
{
    internal ProcessorStepRegistryItem ToRegistryItem(
        TypeDescriber typeDescriber,
        ConstraintMapper constraintMapper)
    {
        return new ProcessorStepRegistryItem
        {
            Name = Metadata.Name,
            Description = Metadata.Description,
            DisplayName = Metadata.DisplayName,
            Repeatable = Repeatable.Enabled,
            IsInformationStep = IsInformationStep,
            Destructive = Metadata.Destructive,
            External = Metadata.External,
            RequiresConfirmation = Metadata.RequiresConfirmation,
            Authorization = Metadata.Authorization,
            // An information step's input is described by its pending InformationRequest,
            // not by its fixed InformationRequestId/Items shape.
            Fields = IsInformationStep ? [] : ToInputDescriptors(typeDescriber, constraintMapper),
            Dependencies = Dependencies
                .OrderBy(x => x.Metadata.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.ToSummary())
                .ToArray(),
            AvailableAfter = AvailableAfter
                .OrderBy(x => x.Metadata.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.ToSummary())
                .ToArray(),
            AvailableUntil = AvailableUntil
                .OrderBy(x => x.Metadata.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.ToSummary())
                .ToArray(),
            Result = ToResultDescriptor(typeDescriber),
        };
    }

    /// <summary>
    /// The step as a summary: how it is named from elsewhere (initial steps, relationships, next and
    /// required steps), with its declared behavior and effective authorization.
    /// </summary>
    /// <returns>The step's <see cref="ProcessorStepSummary"/>.</returns>
    public ProcessorStepSummary ToSummary()
    {
        return new ProcessorStepSummary
        {
            Name = Metadata.Name,
            Description = Metadata.Description,
            DisplayName = Metadata.DisplayName,
            Repeatable = Repeatable.Enabled,
            IsInformationStep = IsInformationStep,
            Destructive = Metadata.Destructive,
            External = Metadata.External,
            RequiresConfirmation = Metadata.RequiresConfirmation,
            Authorization = Metadata.Authorization,
        };
    }

    private ProcessorInputFieldDescriptor[] ToInputDescriptors(
        TypeDescriber typeDescriber,
        ConstraintMapper constraintMapper)
    {
        var properties = StepType.GetProperties();

        // A group's display fields may be declared on any of its inputs; every input of the group
        // publishes them all, in declaration order.
        var groups = properties
            .Select(property => property.GetCustomAttribute<LookupAttribute>())
            .OfType<LookupAttribute>()
            .GroupBy(LookupGroup, StringComparer.Ordinal)
            .ToArray();
        foreach (var group in groups)
        {
            var first = group.First();
            if (group.Skip(1).Any(lookup => !string.Equals(lookup.ServiceName, first.ServiceName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(lookup.ServiceVersion, first.ServiceVersion, StringComparison.Ordinal)
                || !string.Equals(lookup.Source, first.Source, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(lookup.View, first.View, StringComparison.OrdinalIgnoreCase)))
            {
                throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                    $"Lookup group '{group.Key}' on step '{StepType.Name}' must refer to one query on one service version.");
            }
        }

        var displays = groups.ToDictionary(
            x => x.Key,
            x => (IReadOnlyList<string>)x.SelectMany(lookup => lookup.Display).Distinct(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);

        return properties
            .Select(property =>
                ToInputDescriptor(
                    property,
                    typeDescriber,
                    constraintMapper,
                    property.GetCustomAttribute<LookupAttribute>() is { } lookup
                        ? new LookupMetadata
                        {
                            ServiceName = lookup.ServiceName,
                            ServiceVersion = lookup.ServiceVersion,
                            Source = lookup.Source,
                            View = string.IsNullOrWhiteSpace(lookup.View) ? null : lookup.View,
                            Field = lookup.Field,
                            Group = LookupGroup(lookup),
                            Display = displays[LookupGroup(lookup)],
                        }
                        : null))
            .ToArray();
    }

    private static string LookupGroup(LookupAttribute lookup) =>
        !string.IsNullOrWhiteSpace(lookup.Group)
            ? lookup.Group
            : string.IsNullOrWhiteSpace(lookup.View)
                ? $"{lookup.ServiceName}@{lookup.ServiceVersion}:{lookup.Source}"
                : $"{lookup.ServiceName}@{lookup.ServiceVersion}:{lookup.Source}:{lookup.View}";

    private static ProcessorInputFieldDescriptor ToInputDescriptor(
        PropertyInfo property,
        TypeDescriber typeDescriber,
        ConstraintMapper constraintMapper,
        LookupMetadata? lookup)
    {
        var display = property.GetCustomAttribute<DisplayAttribute>();

        return new ProcessorInputFieldDescriptor
        {
            Name = property.Name,
            DisplayName = display?.GetName(),
            Prompt = display?.GetPrompt(),
            Description =
                property.GetCustomAttribute<DescriptionAttribute>()?.Description
                ?? display?.GetDescription(),
            DataType = typeDescriber.GetDescriptor(property),
            Classifications = property.GetDataClassificationNames(),
            Lookup = lookup,
            Constraints = constraintMapper.Map(property),
        };
    }

    private ProcessorStepResultDescriptor? ToResultDescriptor(
        TypeDescriber typeDescriber)
    {
        if (StepResultType is null)
        {
            return null;
        }

        return new ProcessorStepResultDescriptor
        {
            OutputFields = GetResultProperties(StepResultType)
                .Select(property =>
                    ToOutputDescriptor(
                        property,
                        typeDescriber))
                .ToArray(),
        };
    }

    private static ProcessorOutputFieldDescriptor ToOutputDescriptor(
        PropertyInfo property,
        TypeDescriber typeDescriber)
    {
        return new ProcessorOutputFieldDescriptor
        {
            Name = property.Name,
            Description = property.GetCustomAttribute<DescriptionAttribute>()?.Description,
            DataType = typeDescriber.GetDescriptor(property),
            Classifications = property.GetDataClassificationNames(),
        };
    }

    private static PropertyInfo[] GetResultProperties(
        Type resultType)
    {
        if (resultType == typeof(string)
            || resultType.IsPrimitive
            || resultType.IsEnum)
        {
            return [];
        }

        return resultType
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(x => x.GetMethod is not null)
            .ToArray();
    }
}

using System.Collections;
using System.Globalization;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal enum RegistryV1ViolationKind
{
    Required,
    Null,
    Type,
    Length,
    Range,
    Count,
    Choice,
}

internal readonly record struct RegistryV1Value(object? Value, bool Supplied);

internal sealed record RegistryV1ValueViolation(string Path, RegistryV1ViolationKind Kind);

internal interface IRegistryV1ValueReader
{
    RegistryV1Value Read(object container, string memberId);
}

internal interface IRegistryV1ValueEvaluator
{
    IReadOnlyList<RegistryV1ValueViolation> Validate(
        ValueDefinition definition,
        object? value,
        bool supplied,
        IRegistryV1ValueReader? reader = null);
}

internal sealed class RegistryV1ValueEvaluator : IRegistryV1ValueEvaluator
{
    public IReadOnlyList<RegistryV1ValueViolation> Validate(
        ValueDefinition definition,
        object? value,
        bool supplied,
        IRegistryV1ValueReader? reader = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var violations = new List<RegistryV1ValueViolation>();
        ValidateValue(definition, value, supplied, definition.Id, reader, violations);
        return violations;
    }

    private static void ValidateValue(
        ValueDefinition definition,
        object? value,
        bool supplied,
        string path,
        IRegistryV1ValueReader? reader,
        List<RegistryV1ValueViolation> violations)
    {
        if (!supplied)
        {
            if (definition.Presence.Required)
            {
                violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Required));
            }

            return;
        }

        if (value is null)
        {
            if (!definition.Presence.Nullable)
            {
                violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Null));
            }
            else if (definition.Schema.DeniedValues.Any(choice => choice.Kind is "null") ||
                     (definition.Schema.AllowedValues.Count > 0 && !definition.Schema.AllowedValues.Any(choice => choice.Kind is "null")))
            {
                violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Choice));
            }

            return;
        }

        ValidateSchema(definition.Schema, value, path, reader, violations);
    }

    private static void ValidateSchema(
        ValueSchema schema,
        object? value,
        string path,
        IRegistryV1ValueReader? reader,
        List<RegistryV1ValueViolation> violations)
    {
        if (value is null)
        {
            if (schema.Nullable != true)
            {
                violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Null));
            }
            else if (schema.DeniedValues.Any(choice => choice.Kind is "null") ||
                     (schema.AllowedValues.Count > 0 && !schema.AllowedValues.Any(choice => choice.Kind is "null")))
            {
                violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Choice));
            }

            return;
        }

        switch (schema.Type)
        {
            case "string" when ToText(value) is { } text:
                ValidateText(schema, text, path, violations);
                ValidateChoices(schema, text: text, number: null, flag: null, path, violations);
                break;
            case "integer" or "number" when TryNumber(value, out var number):
                if (schema.Type is "integer" && decimal.Truncate(number) != number)
                {
                    violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Type));
                    break;
                }

                ValidateNumber(schema, number, path, violations);
                ValidateChoices(schema, text: null, number: number, flag: null, path, violations);
                break;
            case "boolean" when value is bool flag:
                ValidateChoices(schema, text: null, number: null, flag: flag, path, violations);
                break;
            case "binary" when value is byte[]:
                break;
            case "array" when value is IEnumerable items and not (string or byte[]):
                ValidateArray(schema, items, path, reader, violations);
                break;
            case "object":
                ValidateObject(schema, value, path, reader, violations);
                break;
            default:
                violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Type));
                break;
        }
    }

    private static void ValidateText(ValueSchema schema, string text, string path, List<RegistryV1ValueViolation> violations)
    {
        var length = 0;
        var runes = text.EnumerateRunes();
        while (runes.MoveNext())
        {
            length++;
        }

        if (length < schema.MinLength || length > schema.MaxLength)
        {
            violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Length));
        }
    }

    private static void ValidateNumber(ValueSchema schema, decimal number, string path, List<RegistryV1ValueViolation> violations)
    {
        if (number < schema.Minimum || number > schema.Maximum ||
            number <= schema.ExclusiveMinimum || number >= schema.ExclusiveMaximum)
        {
            violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Range));
        }
    }

    private static void ValidateChoices(
        ValueSchema schema,
        string? text,
        decimal? number,
        bool? flag,
        string path,
        List<RegistryV1ValueViolation> violations)
    {
        var denied = schema.DeniedValues.Any(choice => Matches(choice, text, number, flag));
        var allowed = schema.AllowedValues.Count == 0 || schema.AllowedValues.Any(choice => Matches(choice, text, number, flag));
        if (denied || !allowed)
        {
            violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Choice));
        }
    }

    private static bool Matches(AllowedValueDefinition choice, string? text, decimal? number, bool? flag) =>
        choice.Kind switch
        {
            "string" => text is not null && string.Equals(choice.StringValue, text, StringComparison.Ordinal),
            "integer" or "number" => number is not null && choice.NumericValue == number,
            "boolean" => flag is not null && choice.BooleanValue == flag,
            _ => false,
        };

    private static void ValidateArray(
        ValueSchema schema,
        IEnumerable items,
        string path,
        IRegistryV1ValueReader? reader,
        List<RegistryV1ValueViolation> violations)
    {
        if (schema.Items is not { } itemSchema)
        {
            violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Type));
            return;
        }

        var count = 0;
        foreach (var item in items)
        {
            ValidateSchema(itemSchema, item, string.Create(CultureInfo.InvariantCulture, $"{path}[{count}]"), reader, violations);
            count++;
        }

        if (count < schema.MinItems || count > schema.MaxItems)
        {
            violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Count));
        }
    }

    private static void ValidateObject(
        ValueSchema schema,
        object value,
        string path,
        IRegistryV1ValueReader? reader,
        List<RegistryV1ValueViolation> violations)
    {
        if (value is not IDictionary && (reader is null || schema.AdditionalProperties is not null))
        {
            violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Type));
            return;
        }

        if (schema.Properties is not null)
        {
            foreach (var (id, property) in schema.Properties)
            {
                RegistryV1Value member;
                if (value is IDictionary map)
                {
                    var key = map.Keys.OfType<string>().FirstOrDefault(candidate => string.Equals(candidate, id, StringComparison.Ordinal));
                    member = key is null ? new RegistryV1Value(Value: null, Supplied: false) : new RegistryV1Value(map[key], Supplied: true);
                }
                else if (reader is { } accessor)
                {
                    member = accessor.Read(value, id);
                }
                else
                {
                    violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Type));
                    return;
                }

                ValidateValue(property, member.Value, member.Supplied, $"{path}.{id}", reader, violations);
            }
        }

        if (schema.AdditionalProperties is not null && value is IDictionary values)
        {
            foreach (DictionaryEntry entry in values)
            {
                if (entry.Key is not string key)
                {
                    violations.Add(new RegistryV1ValueViolation(path, RegistryV1ViolationKind.Type));
                    continue;
                }

                if (schema.Properties?.ContainsKey(key) != true)
                {
                    ValidateSchema(schema.AdditionalProperties, entry.Value, $"{path}.{key}", reader, violations);
                }
            }
        }
    }

    private static string? ToText(object value) => value switch
    {
        string text => text,
        Enum member => RegistryV1ValueProjector.Name(member.ToString()),
        Guid uuid => uuid.ToString("D", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        DateTime timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset timestamp => timestamp.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        _ => null,
    };

    private static bool TryNumber(object value, out decimal number)
    {
        if (value is not (byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal))
        {
            number = default;
            return false;
        }

        try
        {
            number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            return true;
        }
        catch (OverflowException)
        {
            number = default;
            return false;
        }
    }
}

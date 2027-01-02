using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry;

internal interface IRegistryV1ValueProjector
{
    ValueDefinition Describe(PropertyInfo property);

    ValueDefinition DescribeType(Type type, string id);
}

internal sealed partial class RegistryV1ValueProjector(ILogger<RegistryV1ValueProjector> logger) : IRegistryV1ValueProjector
{
    private readonly NullabilityInfoContext _nullability = new();

    public ValueDefinition Describe(PropertyInfo property)
    {
        ArgumentNullException.ThrowIfNull(property);
        lock (_nullability)
        {
            return Describe(property, [], input: true);
        }
    }

    public ValueDefinition DescribeType(Type type, string id)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_nullability)
        {
            return new ValueDefinition
            {
                Id = id,
                Presence = new PresenceDefinition { Required = false, Nullable = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null },
                Schema = Shape(type, info: null, nested: false, path: []),
            };
        }
    }

    private ValueDefinition Describe(PropertyInfo property, HashSet<Type> path, bool input)
    {
        var info = _nullability.Create(property);
        var display = property.GetCustomAttribute<DisplayAttribute>();
        var shape = ApplyConstraints(property, Shape(property.PropertyType, info, nested: false, path));
        var item = input ? property.GetCustomAttribute<InputItemAttribute>() : null;

        return new ValueDefinition
        {
            Id = Name(property.Name),
            DisplayName = display?.GetName(),
            Description = property.GetCustomAttribute<DescriptionAttribute>()?.Description ?? display?.GetDescription(),
            Prompt = display?.GetPrompt(),
            ItemType = item is null ? null : Name(item.Type.ToString()),
            Presence = new PresenceDefinition
            {
                Required = property.IsDefined(typeof(RequiredMemberAttribute)) || property.IsDefined(typeof(RequiredAttribute)),
                Nullable = IsNullable(property.PropertyType, info),
            },
            Schema = shape,
            Classifications = [.. property.GetDataClassifications().Select(x => new ClassificationDefinition
            {
                Namespace = x.TaxonomyName,
                Code = x.Value,
            })],
        };
    }

    private ValueSchema ApplyConstraints(PropertyInfo property, ValueSchema schema)
    {
        foreach (var attribute in property.GetCustomAttributes<ValidationAttribute>())
        {
            switch (attribute)
            {
                case RequiredAttribute:
                    break;
                case StringLengthAttribute length when schema.Type is "string":
                    schema = schema with
                    {
                        MinLength = Math.Max(schema.MinLength ?? 0, length.MinimumLength),
                        MaxLength = Math.Min(schema.MaxLength ?? int.MaxValue, length.MaximumLength),
                    };
                    break;
                case MinLengthAttribute minimum when schema.Type is "string":
                    schema = schema with { MinLength = Math.Max(schema.MinLength ?? 0, minimum.Length) };
                    break;
                case MaxLengthAttribute maximum when schema.Type is "string":
                    schema = schema with { MaxLength = Math.Min(schema.MaxLength ?? int.MaxValue, maximum.Length) };
                    break;
                case MinLengthAttribute minimum when schema.Type is "array":
                    schema = schema with { MinItems = Math.Max(schema.MinItems ?? 0, minimum.Length) };
                    break;
                case MaxLengthAttribute maximum when schema.Type is "array":
                    schema = schema with { MaxItems = Math.Min(schema.MaxItems ?? int.MaxValue, maximum.Length) };
                    break;
                case RangeAttribute range when schema.Type is "integer" or "number"
                    && (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) == range.OperandType
                    && TryDecimal(range.Minimum, out var lower) && TryDecimal(range.Maximum, out var upper):
                    schema = schema with
                    {
                        Minimum = range.MinimumIsExclusive ? null : lower,
                        ExclusiveMinimum = range.MinimumIsExclusive ? lower : null,
                        Maximum = range.MaximumIsExclusive ? null : upper,
                        ExclusiveMaximum = range.MaximumIsExclusive ? upper : null,
                    };
                    break;
                default:
                    LogUnsupportedAnnotation(logger, attribute.GetType().Name, property.Name);
                    break;
            }
        }

        if (schema.MinLength > schema.MaxLength || schema.MinItems > schema.MaxItems || schema.Minimum > schema.Maximum)
        {
            throw new KaleidoConfigurationException(RegistryErrorCodes.InvalidRegistration,
                $"Property '{property.Name}' declares incompatible Registry V1 bounds.");
        }

        return schema;
    }

    private static bool TryDecimal(object? bound, out decimal value)
    {
        switch (bound)
        {
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal:
                value = Convert.ToDecimal(bound, CultureInfo.InvariantCulture);
                return true;
            case string text:
                return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
            default:
                value = default;
                return false;
        }
    }

    private ValueSchema Shape(Type declaredType, NullabilityInfo? info, bool nested, HashSet<Type> path)
    {
        var type = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        var nullable = nested ? IsNullable(declaredType, info) : (bool?)null;
        if (type == typeof(byte[]))
        {
            return new ValueSchema { Type = "binary", Nullable = nullable };
        }

        if (type.IsEnum)
        {
            var values = Enum.GetNames(type).Select(name => new AllowedValueDefinition
            {
                Kind = "string",
                StringValue = Name(name),
            }).ToList();
            if (Nullable.GetUnderlyingType(declaredType) is not null)
            {
                values.Add(new AllowedValueDefinition { Kind = "null" });
            }

            return new ValueSchema { Type = "string", Nullable = nullable, AllowedValues = values };
        }

        if (Scalar(type) is { } scalar)
        {
            return scalar with { Nullable = nullable };
        }

        if (type.IsArray)
        {
            if (type.GetArrayRank() != 1 || info?.ElementType is not { } element)
            {
                throw Unsupported(declaredType);
            }

            return new ValueSchema
            {
                Type = "array",
                Nullable = nullable,
                Items = Shape(type.GetElementType() ?? throw Unsupported(declaredType), element, nested: true, path),
            };
        }

        var dictionary = GenericInterface(type, typeof(IDictionary<,>)) ?? GenericInterface(type, typeof(IReadOnlyDictionary<,>));
        if (dictionary is not null)
        {
            return MapShape(type, dictionary, info, nullable, path);
        }

        if (GenericInterface(type, typeof(IEnumerable<>)) is { } sequence)
        {
            return SequenceShape(type, sequence, info, nullable, path);
        }

        return ObjectShape(type, nullable, path);
    }

    private ValueSchema MapShape(Type type, Type dictionary, NullabilityInfo? info, bool? nullable, HashSet<Type> path)
    {
        var arguments = dictionary.GetGenericArguments();
        if (arguments[0] != typeof(string) || info is not { GenericTypeArguments.Length: 2 })
        {
            throw Unsupported(type);
        }

        return new ValueSchema
        {
            Type = "object",
            Nullable = nullable,
            AdditionalProperties = Shape(arguments[1], info.GenericTypeArguments[1], nested: true, path),
        };
    }

    private ValueSchema SequenceShape(Type type, Type sequence, NullabilityInfo? info, bool? nullable, HashSet<Type> path)
    {
        if (info is not { GenericTypeArguments.Length: 1 })
        {
            throw Unsupported(type);
        }

        return new ValueSchema
        {
            Type = "array",
            Nullable = nullable,
            Items = Shape(sequence.GetGenericArguments()[0], info.GenericTypeArguments[0], nested: true, path),
        };
    }

    private ValueSchema ObjectShape(Type type, bool? nullable, HashSet<Type> path)
    {
        if (type == typeof(object) || !path.Add(type))
        {
            throw Unsupported(type);
        }

        try
        {
            var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetMethod is not null && property.GetIndexParameters().Length == 0)
                .ToArray();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (members.Length == 0 || members.Any(member => !names.Add(Name(member.Name))))
            {
                throw Unsupported(type);
            }

            return new ValueSchema
            {
                Type = "object",
                Nullable = nullable,
                Properties = members.ToDictionary(property => Name(property.Name), property => Describe(property, path, input: false), StringComparer.Ordinal),
            };
        }
        finally
        {
            path.Remove(type);
        }
    }

    private static bool IsNullable(Type type, NullabilityInfo? info) =>
        Nullable.GetUnderlyingType(type) is not null || info?.ReadState == NullabilityState.Nullable;

    private static ValueSchema? Scalar(Type type)
    {
        if (type == typeof(Guid))
        {
            return new ValueSchema { Type = "string", Format = "uuid" };
        }

        if (type == typeof(DateOnly))
        {
            return new ValueSchema { Type = "string", Format = "date" };
        }

        if (type == typeof(TimeOnly))
        {
            return new ValueSchema { Type = "string", Format = "time" };
        }

        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            return new ValueSchema { Type = "string", Format = "date-time" };
        }

        if (type == typeof(TimeSpan))
        {
            return new ValueSchema { Type = "string" };
        }
        return Type.GetTypeCode(type) switch
        {
            TypeCode.String => new ValueSchema { Type = "string" },
            TypeCode.Boolean => new ValueSchema { Type = "boolean" },
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16
                or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => new ValueSchema { Type = "integer" },
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal => new ValueSchema { Type = "number" },
            _ => null,
        };
    }

    private static Type? GenericInterface(Type type, Type generic) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == generic
            ? type
            : type.GetInterfaces().FirstOrDefault(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == generic);

    internal static string Name(string member)
    {
        var characters = member.ToCharArray();
        for (var index = 0; index < characters.Length && char.IsUpper(characters[index]); index++)
        {
            if (index > 0 && index + 1 < characters.Length && !char.IsUpper(characters[index + 1]))
            {
                break;
            }

            characters[index] = char.ToLowerInvariant(characters[index]);
        }

        return new string(characters);
    }

    private static KaleidoConfigurationException Unsupported(Type type) =>
        new(RegistryErrorCodes.InvalidRegistration, $"Type '{type}' cannot be described completely by Registry V1.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Registry V1 ignores unsupported validation attribute {Attribute} on {Member}.")]
    private static partial void LogUnsupportedAnnotation(ILogger logger, string attribute, string member);
}

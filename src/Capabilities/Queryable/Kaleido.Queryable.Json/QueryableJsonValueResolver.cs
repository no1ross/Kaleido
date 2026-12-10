using System.Globalization;
using System.Text.Json;
using Kaleido.Exceptions;

namespace Kaleido.Queryable.Json;

/// <summary>Optional conversion of a JSON scalar to the declared CLR type of a Queryable field.</summary>
public sealed class QueryableJsonValueResolver
{
    // ── JsonElement value resolution ──────────────────────────────────────────

    /// <summary>Coerces a JSON scalar; leaves an unknown field raw so the neutral query validator can reject it.</summary>
    /// <param name="element">The transport-decoded scalar.</param>
    /// <param name="targetType">The declared field's CLR type, or null for an unknown field.</param>
    /// <param name="field">Its V1 field id, used in errors without exposing submitted values.</param>
    /// <returns>The typed CLR scalar or null.</returns>
    public object? Resolve(JsonElement element, Type? targetType, string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        // No field metadata available — return raw text; QueryRequestValidator will reject
        if (targetType is null)
        {
            return element.GetRawText();
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => ResolveNumber(element, targetType, field),
            JsonValueKind.String => ResolveString(
                element.GetString() ?? throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterValue,
                    "String JSON element has a null value."), targetType, field),
            _ => throw new KaleidoValidationException(QueryableErrorCodes.InvalidFilterValue,
                $"A value for field '{field}' is a JSON {element.ValueKind.ToString().ToLowerInvariant()}; expected a value of type '{targetType.Name}'."),
        };
    }

    /// <summary>Parses a named enum member, never an arbitrary numeric operator.</summary>
    /// <typeparam name="TEnum">The operator enum.</typeparam>
    /// <param name="raw">The transport's textual name.</param>
    /// <returns>The named member or null.</returns>
    public TEnum? ParseDefined<TEnum>(string raw) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(raw, ignoreCase: true, out var result) && Enum.IsDefined(result) ? result : null;

    // A number is read as the field's own type, so the whole range of an unsigned or wide type
    // reaches the query, and a number the type cannot hold is the caller's mistake (400), never an
    // exception of the reader (#519). An enum field takes a number as its underlying value; the runtime
    // checks that it names a member.
    private static object ResolveNumber(JsonElement element, Type targetType, string field)
    {
        if (targetType.IsEnum)
        {
            return ReadNumber(element, Enum.GetUnderlyingType(targetType)) is { } underlying
                ? Enum.ToObject(targetType, underlying)
                : throw InvalidValue(field, $"a valid '{targetType.Name}' value");
        }

        // Not a number field: the raw text, which the runtime refuses for the field's type.
        return !IsNumber(targetType)
            ? element.GetRawText()
            : ReadNumber(element, targetType) ?? throw InvalidValue(field, $"a number that fits '{targetType.Name}'");
    }

    private static bool IsNumber(Type type) =>
        Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16
            or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64
            or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    // The number as exactly this type, or null when the type cannot hold it.
    private static object? ReadNumber(JsonElement element, Type type) =>
        Type.GetTypeCode(type) switch
        {
            TypeCode.Byte => element.TryGetByte(out var value) ? value : null,
            TypeCode.SByte => element.TryGetSByte(out var value) ? value : null,
            TypeCode.Int16 => element.TryGetInt16(out var value) ? value : null,
            TypeCode.UInt16 => element.TryGetUInt16(out var value) ? value : null,
            TypeCode.Int32 => element.TryGetInt32(out var value) ? value : null,
            TypeCode.UInt32 => element.TryGetUInt32(out var value) ? value : null,
            TypeCode.Int64 => element.TryGetInt64(out var value) ? value : null,
            TypeCode.UInt64 => element.TryGetUInt64(out var value) ? value : null,
            TypeCode.Single => element.TryGetSingle(out var value) && float.IsFinite(value) ? value : null,
            TypeCode.Double => element.TryGetDouble(out var value) && double.IsFinite(value) ? value : null,
            TypeCode.Decimal => element.TryGetDecimal(out var value) ? value : null,
            _ => null,
        };

    private static object ResolveString(string raw, Type targetType, string field)
    {
        if (targetType == typeof(string))
        {
            return raw;
        }

        if (targetType == typeof(Guid))
        {
            return Guid.TryParse(raw, CultureInfo.InvariantCulture, out var guid)
                ? guid : throw InvalidValue(field, "a valid Guid");
        }

        if (targetType == typeof(DateOnly))
        {
            return DateOnly.TryParse(raw, CultureInfo.InvariantCulture, out var date)
                ? date : throw InvalidValue(field, "a valid date (yyyy-MM-dd)");
        }

        if (targetType == typeof(TimeOnly))
        {
            return TimeOnly.TryParse(raw, CultureInfo.InvariantCulture, out var time)
                ? time : throw InvalidValue(field, "a valid time");
        }

        if (targetType == typeof(DateTime))
        {
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime)
                ? dateTime : throw InvalidValue(field, "a valid date-time");
        }

        if (targetType == typeof(DateTimeOffset))
        {
            return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset)
                ? offset : throw InvalidValue(field, "a valid date-time-offset");
        }

        if (targetType == typeof(TimeSpan))
        {
            return TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out var span)
                ? span : throw InvalidValue(field, "a valid duration");
        }

        if (targetType.IsEnum)
        {
            return Enum.TryParse(targetType, raw, ignoreCase: true, out var member)
                ? member : throw InvalidValue(field, $"a valid '{targetType.Name}' value");
        }

        // Unknown type — return raw; QueryRequestValidator will reject with a useful error
        return raw;
    }

    private static KaleidoValidationException InvalidValue(string field, string expected) =>
        new(QueryableErrorCodes.InvalidFilterValue, $"A value for field '{field}' is not {expected}.");
}

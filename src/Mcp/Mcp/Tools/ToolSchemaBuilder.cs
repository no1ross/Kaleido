using System.Text.Json.Nodes;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Mcp.Tools;

/// <summary>Renders published Registry V1 value definitions as MCP tool JSON Schemas.</summary>
internal interface IToolSchemaBuilder
{
    /// <summary>The schema of one named value.</summary>
    JsonObject ForValue(ValueDefinition value, string? description = null);

    /// <summary>Whether the containing object must include the named value.</summary>
    bool IsRequired(ValueDefinition value);
}

internal sealed class ToolSchemaBuilder : IToolSchemaBuilder
{
    public JsonObject ForValue(ValueDefinition value, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var presence = value.Presence ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.UnsupportedDataType,
            "Registry V1 value presence is required to describe an MCP tool input.");

        var schema = TypeSchema(value.Schema, presence.Nullable);
        var text = description ?? value.Description;
        if (!string.IsNullOrWhiteSpace(text))
        {
            schema["description"] = text.Trim();
        }

        if (!string.IsNullOrWhiteSpace(value.Prompt))
        {
            var prompt = value.Prompt.Trim();
            schema["description"] = schema["description"] is { } existing
                ? $"{existing.GetValue<string>()} {prompt}"
                : prompt;
        }

        return schema;
    }

    public bool IsRequired(ValueDefinition value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Presence.Required;
    }

    private JsonObject TypeSchema(ValueSchema schema, bool nullable)
    {
        ArgumentNullException.ThrowIfNull(schema);

        var type = schema.Type switch
        {
            "binary" => "string", // Bytes need a JSON-compatible representation; V1 does not specify an encoding.
            "string" or "integer" or "number" or "boolean" or "array" or "object" => schema.Type,
            _ => throw new KaleidoFrameworkException(FrameworkErrorCodes.UnsupportedDataType,
                $"Unsupported Registry V1 value type '{schema.Type}'."),
        };

        ValidateShape(schema);

        var result = new JsonObject
        {
            ["type"] = nullable ? new JsonArray(type, "null") : JsonValue.Create(type),
        };

        if (schema.Type is not "binary" && !string.IsNullOrWhiteSpace(schema.Format))
        {
            result["format"] = schema.Format;
        }

        switch (schema.Type)
        {
            case "string":
                Set(result, "minLength", schema.MinLength);
                Set(result, "maxLength", schema.MaxLength);
                if (schema.Pattern is not null)
                {
                    result["pattern"] = schema.Pattern;
                }

                break;
            case "binary":
                // String bounds describe characters, not bytes or an unspecified binary encoding.
                break;
            case "integer":
            case "number":
                Set(result, "minimum", schema.Minimum);
                Set(result, "maximum", schema.Maximum);
                Set(result, "exclusiveMinimum", schema.ExclusiveMinimum);
                Set(result, "exclusiveMaximum", schema.ExclusiveMaximum);
                break;
            case "array" when schema.Items is { } items:
                result["items"] = TypeSchema(items, items.Nullable == true);
                Set(result, "minItems", schema.MinItems);
                Set(result, "maxItems", schema.MaxItems);
                break;
            case "object":
                ApplyObjectShape(result, schema);
                break;
        }

        ApplyChoices(result, schema);
        return result;
    }

    private static void ValidateShape(ValueSchema schema)
    {
        var invalidShape = schema.Type switch
        {
            "array" => schema.Items is null || schema.Properties is not null || schema.AdditionalProperties is not null,
            "object" => (schema.Properties is not { Count: > 0 } && schema.AdditionalProperties is null) || schema.Items is not null,
            _ => schema.Items is not null || schema.Properties is not null || schema.AdditionalProperties is not null,
        };
        var invalidChoices = (schema.Type is "array" or "object" or "binary") &&
            (schema.AllowedValues.Count > 0 || schema.DeniedValues.Count > 0);
        if (invalidShape || invalidChoices)
        {
            throw new KaleidoFrameworkException(FrameworkErrorCodes.UnsupportedDataType,
                $"Unsupported or incomplete Registry V1 {schema.Type} shape.");
        }
    }

    private void ApplyObjectShape(JsonObject result, ValueSchema schema)
    {
        if (schema.Properties is { } properties)
        {
            var fields = new JsonObject();
            var required = new List<string>();
            foreach (var (key, property) in properties)
            {
                if (!string.Equals(key, property.Id, StringComparison.Ordinal))
                {
                    throw new KaleidoFrameworkException(FrameworkErrorCodes.UnsupportedDataType,
                        $"Registry V1 property '{key}' does not match its ID.");
                }

                fields[key] = ForValue(property);
                if (property.Presence.Required)
                {
                    required.Add(key);
                }
            }

            result["properties"] = fields;
            if (required.Count > 0)
            {
                result["required"] = new JsonArray([.. required.Select(key => (JsonNode)key)]);
            }
        }

        if (schema.AdditionalProperties is { } additional)
        {
            result["additionalProperties"] = TypeSchema(additional, additional.Nullable == true);
        }
    }

    private static void ApplyChoices(JsonObject result, ValueSchema schema)
    {
        if (schema.AllowedValues.Count > 0)
        {
            result["enum"] = new JsonArray(schema.AllowedValues.Select(Choice).ToArray());
        }

        if (schema.DeniedValues.Count > 0)
        {
            result["not"] = new JsonObject
            {
                ["enum"] = new JsonArray(schema.DeniedValues.Select(Choice).ToArray()),
            };
        }
    }

    private static JsonNode? Choice(AllowedValueDefinition choice) => choice.Kind switch
    {
        "string" when choice.StringValue is { } text => JsonValue.Create(text),
        "integer" or "number" when choice.NumericValue is { } number => JsonValue.Create(number),
        "boolean" when choice.BooleanValue is { } flag => JsonValue.Create(flag),
        "null" => null,
        _ => throw new KaleidoFrameworkException(FrameworkErrorCodes.UnsupportedDataType,
            $"Unsupported Registry V1 choice kind '{choice.Kind}'."),
    };

    private static void Set(JsonObject schema, string name, int? value)
    {
        if (value is not null)
        {
            schema[name] = value.Value;
        }
    }

    private static void Set(JsonObject schema, string name, decimal? value)
    {
        if (value is not null)
        {
            schema[name] = JsonValue.Create(value.Value);
        }
    }
}

using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Mcp.Tools.UnitTests;

public sealed class ToolSchemaBuilderTests : Kaleido.UnitTests.SutFixture
{
    private static ToolSchemaBuilder CreateSut() => new();

    private static ValueDefinition Value(ValueSchema schema, bool required = false, bool nullable = false) => new()
    {
        Id = "field",
        Presence = new PresenceDefinition { Required = required, Nullable = nullable },
        Schema = schema,
    };

    [Theory]
    [InlineData("integer", null)]
    [InlineData("number", "decimal")]
    [InlineData("boolean", null)]
    [InlineData("string", "uuid")]
    [InlineData("string", "date")]
    [InlineData("string", "date-time-offset")]
    [InlineData("string", "duration")]
    [InlineData("string", "email")]
    [InlineData("string", "uri")]
    public void ForValue_PreservesPublishedTypesAndFormats(string type, string? format)
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema { Type = type, Format = format }));

        Assert.Equal(type, schema["type"]?.GetValue<string>());
        Assert.Equal(format, schema["format"]?.GetValue<string>());
    }

    [Fact]
    public void ForValue_AllowedAndDeniedChoices_UseExactTypedValues()
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema
        {
            Type = "string",
            AllowedValues =
            [
                new AllowedValueDefinition { Kind = "string", StringValue = "Outpatient", Id = "other", Description = "At a clinic" },
                new AllowedValueDefinition { Kind = "string", StringValue = "INPATIENT" },
            ],
            DeniedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "INPATIENT" }],
        }));

        Assert.Equal(["Outpatient", "INPATIENT"], schema["enum"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal("INPATIENT", schema["not"]?["enum"]?[0]?.GetValue<string>());
        Assert.Null(schema["description"]);
    }

    [Fact]
    public void ForValue_NumericBoundsAndChoices_AreNotTurnedIntoStringsOrRounded()
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema
        {
            Type = "number",
            Minimum = 0.5m,
            Maximum = 10m,
            ExclusiveMinimum = 1.25m,
            ExclusiveMaximum = 9.5m,
            AllowedValues =
            [
                new AllowedValueDefinition { Kind = "number", NumericValue = 1.25m },
                new AllowedValueDefinition { Kind = "integer", NumericValue = 3m },
            ],
            DeniedValues = [new AllowedValueDefinition { Kind = "number", NumericValue = 3m }],
        }));

        Assert.Equal(0.5m, schema["minimum"]?.GetValue<decimal>());
        Assert.Equal(10m, schema["maximum"]?.GetValue<decimal>());
        Assert.Equal(1.25m, schema["exclusiveMinimum"]?.GetValue<decimal>());
        Assert.Equal(9.5m, schema["exclusiveMaximum"]?.GetValue<decimal>());
        Assert.Equal(1.25m, schema["enum"]?[0]?.GetValue<decimal>());
        Assert.Equal(3m, schema["enum"]?[1]?.GetValue<decimal>());
        Assert.Equal(3m, schema["not"]?["enum"]?[0]?.GetValue<decimal>());
    }

    [Fact]
    public void ForValue_TextBoundsPatternAndBooleanChoices()
    {
        var builder = CreateSut();
        var text = builder.ForValue(Value(new ValueSchema
        {
            Type = "string",
            MinLength = 0,
            MaxLength = 20,
            Pattern = "^[A-Z]+$",
        }, required: true));
        var boolean = builder.ForValue(Value(new ValueSchema
        {
            Type = "boolean",
            AllowedValues = [new AllowedValueDefinition { Kind = "boolean", BooleanValue = false }],
        }));

        Assert.Equal(0, text["minLength"]?.GetValue<int>());
        Assert.Equal(20, text["maxLength"]?.GetValue<int>());
        Assert.Equal("^[A-Z]+$", text["pattern"]?.GetValue<string>());
        Assert.False(boolean["enum"]?[0]?.GetValue<bool>());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ForValue_RequiredAndNullable_AreIndependent(bool required, bool nullable)
    {
        var value = Value(new ValueSchema { Type = "string" }, required, nullable);
        var schema = CreateSut().ForValue(value);

        Assert.Equal(required, CreateSut().IsRequired(value));
        if (nullable)
        {
            Assert.Equal(["string", "null"], schema["type"]!.AsArray().Select(x => x!.GetValue<string>()));
        }
        else
        {
            Assert.Equal("string", schema["type"]?.GetValue<string>());
        }

        Assert.Null(schema["minLength"]);
    }

    [Fact]
    public void ForValue_NullChoice_IsGovernedByEnumAndDenial()
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema
        {
            Type = "string",
            AllowedValues = [new AllowedValueDefinition { Kind = "null" }, new AllowedValueDefinition { Kind = "string", StringValue = "yes" }],
            DeniedValues = [new AllowedValueDefinition { Kind = "null" }],
        }, nullable: true));

        Assert.Null(schema["enum"]?[0]);
        Assert.Equal("yes", schema["enum"]?[1]?.GetValue<string>());
        Assert.Null(schema["not"]?["enum"]?[0]);
    }

    [Fact]
    public void ForValue_NestedArraysMapsAndProperties_PreservePresenceAndItemNullability()
    {
        var property = Value(new ValueSchema { Type = "integer" }, required: true, nullable: true) with { Id = "count" };
        var schema = CreateSut().ForValue(Value(new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["count"] = property,
                ["tags"] = Value(new ValueSchema { Type = "array", Items = new ValueSchema { Type = "string", Nullable = true, Format = "uuid" }, MinItems = 1, MaxItems = 3 }) with { Id = "tags" },
            },
            AdditionalProperties = new ValueSchema
            {
                Type = "array",
                Nullable = true,
                Items = new ValueSchema { Type = "boolean", Nullable = true },
            },
        }));

        Assert.Equal("object", schema["type"]?.GetValue<string>());
        Assert.Equal("count", schema["required"]?[0]?.GetValue<string>());
        Assert.Single(schema["required"]!.AsArray());
        Assert.Equal(["integer", "null"], schema["properties"]?["count"]?["type"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(1, schema["properties"]?["tags"]?["minItems"]?.GetValue<int>());
        Assert.Equal(3, schema["properties"]?["tags"]?["maxItems"]?.GetValue<int>());
        Assert.Equal("uuid", schema["properties"]?["tags"]?["items"]?["format"]?.GetValue<string>());
        Assert.Equal(["string", "null"], schema["properties"]?["tags"]?["items"]?["type"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(["array", "null"], schema["additionalProperties"]?["type"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(["boolean", "null"], schema["additionalProperties"]?["items"]?["type"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    [Fact]
    public void ForValue_MapOnlyObjectPreservesTheValueSchemaWithoutInventingFields()
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema
        {
            Type = "object",
            AdditionalProperties = new ValueSchema { Type = "integer", Nullable = true },
        }));

        Assert.Null(schema["properties"]);
        Assert.Null(schema["required"]);
        Assert.Equal(["integer", "null"], schema["additionalProperties"]?["type"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    [Fact]
    public void ForValue_ObjectWithOnlyOptionalProperties_DoesNotRequireAny()
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["note"] = Value(new ValueSchema { Type = "string" }) with { Id = "note" },
            },
        }));

        Assert.NotNull(schema["properties"]?["note"]);
        Assert.Null(schema["required"]);
    }

    [Fact]
    public void ForValue_IncompatibleShapesAndContainerChoices_FailClosed()
    {
        ValueSchema[] shapes =
        [
            new() { Type = "array", Items = new ValueSchema { Type = "string" }, Properties = new Dictionary<string, ValueDefinition>() },
            new() { Type = "array", Items = new ValueSchema { Type = "string" }, AdditionalProperties = new ValueSchema { Type = "string" } },
            new() { Type = "object", Properties = new Dictionary<string, ValueDefinition> { ["note"] = Value(new ValueSchema { Type = "string" }) with { Id = "note" } }, Items = new ValueSchema { Type = "string" } },
            new() { Type = "string", Items = new ValueSchema { Type = "string" } },
            new() { Type = "string", Properties = new Dictionary<string, ValueDefinition>() },
            new() { Type = "boolean", AdditionalProperties = new ValueSchema { Type = "string" } },
            new() { Type = "integer", Properties = new Dictionary<string, ValueDefinition>() },
            new() { Type = "binary", AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "AA==" }] },
            new() { Type = "array", Items = new ValueSchema { Type = "string" }, DeniedValues = [new AllowedValueDefinition { Kind = "null" }] },
            new() { Type = "array", Items = new ValueSchema { Type = "string" }, AllowedValues = [new AllowedValueDefinition { Kind = "null" }] },
            new() { Type = "object", AdditionalProperties = new ValueSchema { Type = "string" }, AllowedValues = [new AllowedValueDefinition { Kind = "null" }] },
            new() { Type = "object", Properties = new Dictionary<string, ValueDefinition> { ["note"] = Value(new ValueSchema { Type = "string" }) with { Id = "note" } }, DeniedValues = [new AllowedValueDefinition { Kind = "null" }] },
        ];

        foreach (var shape in shapes)
        {
            Assert.Throws<KaleidoFrameworkException>(() => CreateSut().ForValue(Value(shape)));
        }
    }

    [Fact]
    public void ForValue_BinaryBytes_DoNotClaimAnEncoding()
    {
        var schema = CreateSut().ForValue(Value(new ValueSchema { Type = "binary" }));

        Assert.Equal("string", schema["type"]?.GetValue<string>());
        Assert.Null(schema["format"]);
    }

    [Fact]
    public void ForValue_DescriptionOverrideAndPrompt_ArePresentationOnly()
    {
        var value = Value(new ValueSchema { Type = "string" }) with
        {
            Description = "Published meaning",
            Prompt = "Please enter it.",
        };

        Assert.Equal("Published meaning Please enter it.", CreateSut().ForValue(value)["description"]?.GetValue<string>());
        Assert.Equal("Overridden meaning Please enter it.", CreateSut().ForValue(value, "  Overridden meaning  ")["description"]?.GetValue<string>());
        Assert.Equal("Please enter it.", CreateSut().ForValue(value, "  ")["description"]?.GetValue<string>());
    }

    [Fact]
    public void ForValue_UnsupportedOrIncompleteShapes_FailClosed()
    {
        var builder = CreateSut();

        Assert.Throws<KaleidoFrameworkException>(() => builder.ForValue(Value(new ValueSchema { Type = "unknown" })));
        Assert.Throws<KaleidoFrameworkException>(() => builder.ForValue(Value(new ValueSchema { Type = "array" })));
        Assert.Throws<KaleidoFrameworkException>(() => builder.ForValue(Value(new ValueSchema { Type = "object" })));
        Assert.Throws<KaleidoFrameworkException>(() => builder.ForValue(Value(new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition> { ["wrong"] = Value(new ValueSchema { Type = "string" }) },
        })));
        Assert.Throws<KaleidoFrameworkException>(() => builder.ForValue(Value(new ValueSchema
        {
            Type = "string",
            AllowedValues = [new AllowedValueDefinition { Kind = "unsupported" }],
        })));
    }

    [Fact]
    public void ForValue_NullValue_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CreateSut().ForValue(null!));
    }
}

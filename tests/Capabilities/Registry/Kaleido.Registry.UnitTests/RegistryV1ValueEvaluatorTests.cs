using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.UnitTests;

public sealed class RegistryV1ValueEvaluatorTests : Kaleido.UnitTests.SutFixture
{
    private static RegistryV1ValueEvaluator CreateSut() => new();

    [Fact]
    public void Validate_DistinguishesMissingNullEmptyAndWhitespace()
    {
        var evaluator = CreateSut();
        var definition = Value("name", new ValueSchema { Type = "string", MinLength = 1 }, required: true);

        Assert.Equal(RegistryV1ViolationKind.Required, Assert.Single(evaluator.Validate(definition, null, supplied: false)).Kind);
        Assert.Equal(RegistryV1ViolationKind.Null, Assert.Single(evaluator.Validate(definition, null, supplied: true)).Kind);
        Assert.Equal(RegistryV1ViolationKind.Length, Assert.Single(evaluator.Validate(definition, string.Empty, supplied: true)).Kind);
        Assert.Empty(evaluator.Validate(definition, " ", supplied: true));
    }

    [Fact]
    public void Validate_DateTimeField_AcceptsTheDeclaredWireDateTimeShape()
    {
        var definition = Value("recordedUtc", new ValueSchema { Type = "string", Format = "date-time" });

        Assert.Empty(CreateSut().Validate(definition, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), supplied: true));
    }

    [Fact]
    public void Validate_CountsUnicodeScalarsRatherThanUtf16Units()
    {
        var definition = Value("letter", new ValueSchema { Type = "string", MinLength = 2 });

        Assert.Equal(RegistryV1ViolationKind.Length,
            Assert.Single(CreateSut().Validate(definition, "\U0001F600", supplied: true)).Kind);
    }

    [Fact]
    public void Validate_PreservesExactNumericBounds()
    {
        var definition = Value("number", new ValueSchema { Type = "integer", Minimum = 9007199254740993m });

        Assert.Equal(RegistryV1ViolationKind.Range,
            Assert.Single(CreateSut().Validate(definition, 9007199254740992L, supplied: true)).Kind);
        Assert.Empty(CreateSut().Validate(definition, 9007199254740993L, supplied: true));
    }

    [Fact]
    public void Validate_ExclusiveBoundsRejectTheirEndpoints()
    {
        var definition = Value("number", new ValueSchema { Type = "integer", ExclusiveMinimum = 1m, ExclusiveMaximum = 10m });
        var evaluator = CreateSut();

        Assert.Equal(RegistryV1ViolationKind.Range, Assert.Single(evaluator.Validate(definition, 1, supplied: true)).Kind);
        Assert.Equal(RegistryV1ViolationKind.Range, Assert.Single(evaluator.Validate(definition, 10, supplied: true)).Kind);
        Assert.Empty(evaluator.Validate(definition, 2, supplied: true));
        Assert.Empty(evaluator.Validate(definition, 9, supplied: true));
    }

    [Fact]
    public void Validate_DeniedChoicesTakePrecedenceOverAllowedChoices()
    {
        var choice = new AllowedValueDefinition { Kind = "string", StringValue = "blocked" };
        var definition = Value("status", new ValueSchema
        {
            Type = "string",
            AllowedValues = [choice, new AllowedValueDefinition { Kind = "string", StringValue = "open" }],
            DeniedValues = [choice],
        });

        Assert.Equal(RegistryV1ViolationKind.Choice,
            Assert.Single(CreateSut().Validate(definition, "blocked", supplied: true)).Kind);
        Assert.Empty(CreateSut().Validate(definition, "open", supplied: true));
    }

    [Fact]
    public void Validate_RecursiveArrayAndMapRulesUseTheV1Definition()
    {
        var definition = Value("tags", new ValueSchema
        {
            Type = "object",
            AdditionalProperties = new ValueSchema
            {
                Type = "array",
                MinItems = 1,
                Items = new ValueSchema { Type = "string", MinLength = 2, Nullable = false },
            },
        });
        var values = new Dictionary<string, object?> { ["group"] = new[] { "a" } };

        var violation = Assert.Single(CreateSut().Validate(definition, values, supplied: true));
        Assert.Equal(("tags.group[0]", RegistryV1ViolationKind.Length), (violation.Path, violation.Kind));
    }

    [Fact]
    public void Validate_NullableEnumChoices_WorkInsideArraysAndMaps()
    {
        var side = new ValueSchema
        {
            Type = "string",
            Nullable = true,
            AllowedValues =
            [
                new AllowedValueDefinition { Kind = "string", StringValue = "left" },
                new AllowedValueDefinition { Kind = "null" },
            ],
        };
        var array = Value("sides", new ValueSchema { Type = "array", Items = side });
        var map = Value("byName", new ValueSchema { Type = "object", AdditionalProperties = side });
        var evaluator = CreateSut();

        Assert.Empty(evaluator.Validate(array, new string?[] { "left", null }, supplied: true));
        Assert.Empty(evaluator.Validate(map, new Dictionary<string, string?> { ["unknown"] = null }, supplied: true));
        string[] unknown = ["right"];
        var violation = Assert.Single(evaluator.Validate(array, unknown, supplied: true));
        Assert.Equal(("sides[0]", RegistryV1ViolationKind.Choice), (violation.Path, violation.Kind));
    }

    [Fact]
    public void Validate_ObjectMemberUsesProvidedClrBindingWithoutInspectingAttributes()
    {
        var definition = Value("address", new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["code"] = Value("code", new ValueSchema { Type = "string", MinLength = 2 }, required: true),
            },
        });
        var binding = new Mock<IRegistryV1ValueReader>();
        binding.Setup(x => x.Read(It.IsAny<object>(), "code")).Returns(new RegistryV1Value("Z", Supplied: true));

        var violation = Assert.Single(CreateSut().Validate(definition, new Address(), supplied: true, binding.Object));

        Assert.Equal(("address.code", RegistryV1ViolationKind.Length), (violation.Path, violation.Kind));
        binding.Verify(x => x.Read(It.IsAny<object>(), "code"), Times.Once);
    }

    [Fact]
    public void Validate_NullableEnumChoices_AllowNullAndNamedValuesButNotOtherValues()
    {
        var definition = Value("bodySide", new ValueSchema
        {
            Type = "string",
            AllowedValues =
            [
                new AllowedValueDefinition { Kind = "string", StringValue = "left" },
                new AllowedValueDefinition { Kind = "string", StringValue = "right" },
                new AllowedValueDefinition { Kind = "null" },
            ],
        }) with
        { Presence = new PresenceDefinition { Required = false, Nullable = true } };
        var evaluator = CreateSut();

        Assert.Empty(evaluator.Validate(definition, null, supplied: false));
        Assert.Empty(evaluator.Validate(definition, null, supplied: true));
        Assert.Empty(evaluator.Validate(definition, "left", supplied: true));
        Assert.Equal(RegistryV1ViolationKind.Choice, Assert.Single(evaluator.Validate(definition, "unknown", supplied: true)).Kind);
        Assert.Equal(RegistryV1ViolationKind.Choice,
            Assert.Single(evaluator.Validate(definition with { Schema = definition.Schema with { AllowedValues = definition.Schema.AllowedValues.Take(2).ToArray() } }, null, supplied: true)).Kind);
    }

    [Fact]
    public void Validate_ExplicitNullFollowsAllowedAndDeniedChoices()
    {
        var choice = new AllowedValueDefinition { Kind = "null" };
        var definition = Value("response", new ValueSchema
        {
            Type = "string",
            AllowedValues = [choice],
            DeniedValues = [choice],
        }) with
        {
            Presence = new PresenceDefinition { Required = false, Nullable = true },
        };

        Assert.Equal(RegistryV1ViolationKind.Choice,
            Assert.Single(CreateSut().Validate(definition, null, supplied: true)).Kind);
    }

    [Fact]
    public void Validate_MapRequiresStringKeyedValuesEvenWithAnObjectReader()
    {
        var definition = Value("labels", new ValueSchema
        {
            Type = "object",
            AdditionalProperties = new ValueSchema { Type = "string" },
        });

        Assert.Equal(RegistryV1ViolationKind.Type,
            Assert.Single(CreateSut().Validate(definition, new Address(), supplied: true, Mock.Of<IRegistryV1ValueReader>())).Kind);
    }

    [Fact]
    public void Validate_KnownObjectMemberRequiresTheExactV1Id()
    {
        var definition = Value("item", new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["code"] = Value("code", new ValueSchema { Type = "string" }, required: true),
            },
        });
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["CODE"] = "A" };

        Assert.Equal(RegistryV1ViolationKind.Required,
            Assert.Single(CreateSut().Validate(definition, values, supplied: true)).Kind);
    }

    [Fact]
    public void Validate_MapRejectsNonStringKeys()
    {
        var definition = Value("labels", new ValueSchema
        {
            Type = "object",
            AdditionalProperties = new ValueSchema { Type = "string" },
        });

        Assert.Equal(RegistryV1ViolationKind.Type,
            Assert.Single(CreateSut().Validate(definition, new Dictionary<int, string> { [1] = "A" }, supplied: true)).Kind);
    }

    private static ValueDefinition Value(string id, ValueSchema schema, bool required = false) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = required, Nullable = false },
        Schema = schema,
    };

    private sealed class Address;
}

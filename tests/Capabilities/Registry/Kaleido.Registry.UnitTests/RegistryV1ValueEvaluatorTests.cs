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

    [Theory]
    [InlineData("uuid", "9a45a4fb-76b7-41ea-b78a-81f00e1e12b2")]
    [InlineData("date", "2026-02-03")]
    [InlineData("time", "12:34:56.0000000")]
    [InlineData("date-time", "2026-02-03T12:34:56.0000000+00:00")]
    public void Validate_TypedTextScalarsMatchTheirCanonicalChoices(string format, string expected)
    {
        object value = format switch
        {
            "uuid" => Guid.Parse(expected),
            "date" => new DateOnly(2026, 2, 3),
            "time" => new TimeOnly(12, 34, 56),
            _ => new DateTimeOffset(2026, 2, 3, 12, 34, 56, TimeSpan.Zero),
        };
        var definition = Value("field", new ValueSchema
        {
            Type = "string",
            Format = format,
            AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = expected }],
        });

        Assert.Empty(CreateSut().Validate(definition, value, supplied: true));
        Assert.Equal(RegistryV1ViolationKind.Choice,
            Assert.Single(CreateSut().Validate(definition with
            {
                Schema = definition.Schema with { AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "other" }] },
            }, value, supplied: true)).Kind);
    }

    [Fact]
    public void Validate_EnumAndDurationUseCanonicalTextAndOrdinalChoices()
    {
        var evaluator = CreateSut();
        var side = Value("side", new ValueSchema
        {
            Type = "string",
            AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "left" }],
        });
        var duration = Value("duration", new ValueSchema
        {
            Type = "string",
            AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "01:02:03" }],
        });

        Assert.Empty(evaluator.Validate(side, Side.Left, supplied: true));
        Assert.Equal(RegistryV1ViolationKind.Choice, Assert.Single(evaluator.Validate(side, "Left", supplied: true)).Kind);
        Assert.Empty(evaluator.Validate(duration, new TimeSpan(1, 2, 3), supplied: true));
    }

    [Theory]
    [InlineData(false, false, "Required")]
    [InlineData(false, true, "Null")]
    [InlineData(true, false, "Required")]
    [InlineData(true, true, "Null")]
    public void Validate_PresenceSeparatesOmissionFromExplicitNull(bool required, bool supplied, string expected)
    {
        var definition = Value("field", new ValueSchema { Type = "string" }, required);
        var violations = CreateSut().Validate(definition, null, supplied);

        if (!required && !supplied)
        {
            Assert.Empty(violations);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(violations).Kind.ToString());
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Validate_NullablePresenceAcceptsNullButStillRequiresSupply(bool required, bool supplied)
    {
        var definition = Value("field", new ValueSchema { Type = "string" }, required) with
        { Presence = new PresenceDefinition { Required = required, Nullable = true } };
        var violations = CreateSut().Validate(definition, null, supplied);

        if (required && !supplied)
        {
            Assert.Equal(RegistryV1ViolationKind.Required, Assert.Single(violations).Kind);
        }
        else
        {
            Assert.Empty(violations);
        }
    }

    [Theory]
    [InlineData("", "Length")]
    [InlineData("A", "Length")]
    [InlineData("A\U0001F600", null)]
    [InlineData("\U0001F600\U0001F600\U0001F600", null)]
    [InlineData("A\U0001F600BC", "Length")]
    public void Validate_StringLengthCountsUnicodeScalarsAtBothBounds(string text, string? expected)
    {
        var definition = Value("text", new ValueSchema { Type = "string", MinLength = 2, MaxLength = 3 });
        var violations = CreateSut().Validate(definition, text, supplied: true);
        if (expected is { } kind)
        {
            Assert.Equal(kind, Assert.Single(violations).Kind.ToString());
        }
        else
        {
            Assert.Empty(violations);
        }
    }

    [Theory]
    [InlineData("integer", 2.5)]
    [InlineData("integer", "2")]
    [InlineData("number", double.PositiveInfinity)]
    [InlineData("number", double.NaN)]
    [InlineData("number", double.MaxValue)]
    [InlineData("number", float.MaxValue)]
    [InlineData("boolean", 1)]
    [InlineData("boolean", "true")]
    [InlineData("binary", "AQI=")]
    [InlineData("array", "abc")]
    [InlineData("array", 42)]
    [InlineData("number", "1.5")]
    [InlineData("integer", DayOfWeek.Friday)]
    [InlineData("string", 42)]
    public void Validate_DoesNotCoerceMismatchedOrUnrepresentableValues(string type, object value)
    {
        var schema = new ValueSchema { Type = type, Items = type == "array" ? new ValueSchema { Type = "integer" } : null };
        Assert.Equal(RegistryV1ViolationKind.Type, Assert.Single(CreateSut().Validate(Value("field", schema), value, supplied: true)).Kind);
    }

    [Fact]
    public void Validate_BytesAreBinaryButNeverAnArray()
    {
        byte[] bytes = [1, 2];
        var evaluator = CreateSut();
        Assert.Empty(evaluator.Validate(Value("content", new ValueSchema { Type = "binary" }), bytes, supplied: true));
        Assert.Equal(RegistryV1ViolationKind.Type,
            Assert.Single(evaluator.Validate(Value("items", new ValueSchema
            {
                Type = "array",
                Items = new ValueSchema { Type = "integer" },
            }), bytes, supplied: true)).Kind);
    }

    [Theory]
    [InlineData(0, "Range")]
    [InlineData(1, null)]
    [InlineData(10, null)]
    [InlineData(11, "Range")]
    public void Validate_InclusiveNumericBoundsAcceptEndpoints(int number, string? expected)
    {
        var definition = Value("number", new ValueSchema { Type = "integer", Minimum = 1, Maximum = 10 });
        var violations = CreateSut().Validate(definition, number, supplied: true);
        if (expected is { } kind)
        {
            Assert.Equal(kind, Assert.Single(violations).Kind.ToString());
        }
        else
        {
            Assert.Empty(violations);
        }
    }

    [Fact]
    public void Validate_UnsignedMaximumIsComparedExactlyAgainstDecimalBounds()
    {
        var definition = Value("number", new ValueSchema { Type = "integer", Maximum = 18446744073709551614m });
        Assert.Equal(RegistryV1ViolationKind.Range,
            Assert.Single(CreateSut().Validate(definition, ulong.MaxValue, supplied: true)).Kind);
        Assert.Empty(CreateSut().Validate(definition with
        {
            Schema = definition.Schema with { Maximum = 18446744073709551615m },
        }, ulong.MaxValue, supplied: true));
    }

    [Fact]
    public void Validate_NumericAndBooleanChoicesUseValuesNotLabelsOrClrWidths()
    {
        var evaluator = CreateSut();
        var number = Value("number", new ValueSchema
        {
            Type = "number",
            AllowedValues = [new AllowedValueDefinition { Kind = "number", NumericValue = 1.5m, DisplayName = "other" }],
            DeniedValues = [new AllowedValueDefinition { Kind = "number", NumericValue = 2m }],
        });
        var flag = Value("flag", new ValueSchema
        {
            Type = "boolean",
            AllowedValues = [new AllowedValueDefinition { Kind = "boolean", BooleanValue = true }],
        });

        Assert.Empty(evaluator.Validate(number, 1.5m, supplied: true));
        Assert.Equal(RegistryV1ViolationKind.Choice, Assert.Single(evaluator.Validate(number, 2L, supplied: true)).Kind);
        Assert.Equal(RegistryV1ViolationKind.Choice, Assert.Single(evaluator.Validate(number, 3m, supplied: true)).Kind);
        Assert.Empty(evaluator.Validate(flag, true, supplied: true));
        Assert.Equal(RegistryV1ViolationKind.Choice, Assert.Single(evaluator.Validate(flag, false, supplied: true)).Kind);
    }

    [Theory]
    [InlineData(0, "Count")]
    [InlineData(1, null)]
    [InlineData(2, null)]
    [InlineData(3, "Count")]
    public void Validate_ArrayCountsAreInclusive(int count, string? expected)
    {
        var definition = Value("items", new ValueSchema
        {
            Type = "array",
            Items = new ValueSchema { Type = "integer" },
            MinItems = 1,
            MaxItems = 2,
        });
        var violations = CreateSut().Validate(definition, Enumerable.Range(0, count).ToArray(), supplied: true);
        if (expected is { } kind)
        {
            Assert.Equal(kind, Assert.Single(violations).Kind.ToString());
        }
        else
        {
            Assert.Empty(violations);
        }
    }

    [Fact]
    public void Validate_ArrayWithoutItemsFailsClosedAndNestedNullUsesItemSchema()
    {
        var evaluator = CreateSut();
        var missing = Value("items", new ValueSchema { Type = "array" });
        Assert.Equal(RegistryV1ViolationKind.Type, Assert.Single(evaluator.Validate(missing, Array.Empty<int>(), supplied: true)).Kind);

        var items = missing with
        {
            Schema = missing.Schema with
            {
                Items = new ValueSchema
                {
                    Type = "string",
                    Nullable = true,
                    DeniedValues = [new AllowedValueDefinition { Kind = "null" }]
                }
            }
        };
        var violation = Assert.Single(evaluator.Validate(items, new string?[] { null }, supplied: true));
        Assert.Equal(("items[0]", RegistryV1ViolationKind.Choice), (violation.Path, violation.Kind));
    }

    [Fact]
    public void Validate_ArrayItemsRespectTheirOwnNullability()
    {
        var definition = Value("items", new ValueSchema
        {
            Type = "array",
            Items = new ValueSchema { Type = "string", Nullable = false },
        });
        string?[] values = [null];
        var evaluator = CreateSut();

        var violation = Assert.Single(evaluator.Validate(definition, values, supplied: true));
        Assert.Equal(("items[0]", RegistryV1ViolationKind.Null), (violation.Path, violation.Kind));
        var item = Assert.IsType<ValueSchema>(definition.Schema.Items);
        Assert.Empty(evaluator.Validate(definition with
        {
            Schema = definition.Schema with { Items = item with { Nullable = true } },
        }, values, supplied: true));
    }

    [Fact]
    public void Validate_ObjectReaderReportsMissingAndNullMembersWithoutInspectingClrProperties()
    {
        var definition = Value("item", new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["missing"] = Value("missing", new ValueSchema { Type = "string" }, required: true),
                ["null"] = Value("null", new ValueSchema { Type = "string" }),
            },
        });
        var reader = new Mock<IRegistryV1ValueReader>();
        reader.Setup(x => x.Read(It.IsAny<object>(), "missing")).Returns(new RegistryV1Value(null, Supplied: false));
        reader.Setup(x => x.Read(It.IsAny<object>(), "null")).Returns(new RegistryV1Value(null, Supplied: true));

        var violations = CreateSut().Validate(definition, new Address(), supplied: true, reader.Object);
        Assert.Equal([("item.missing", RegistryV1ViolationKind.Required), ("item.null", RegistryV1ViolationKind.Null)],
            violations.Select(x => (x.Path, x.Kind)));
        reader.Verify(x => x.Read(It.IsAny<object>(), It.IsAny<string>()), Times.Exactly(2));
    }

    [Fact]
    public void Validate_ObjectMapChecksExtraValuesButDoesNotTreatKnownPropertiesAsExtra()
    {
        var definition = Value("item", new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["code"] = Value("code", new ValueSchema { Type = "string", MinLength = 2 }, required: true),
            },
            AdditionalProperties = new ValueSchema { Type = "integer" },
        });
        var map = new Dictionary<string, object?> { ["code"] = "AB", ["extra"] = "wrong" };
        var violation = Assert.Single(CreateSut().Validate(definition, map, supplied: true));
        Assert.Equal(("item.extra", RegistryV1ViolationKind.Type), (violation.Path, violation.Kind));
    }

    private enum Side { Left, Right }

    private static ValueDefinition Value(string id, ValueSchema schema, bool required = false) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = required, Nullable = false },
        Schema = schema,
    };

    private sealed class Address;
}

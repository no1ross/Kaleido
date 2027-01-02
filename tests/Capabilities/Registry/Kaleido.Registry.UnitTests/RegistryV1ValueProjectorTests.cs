using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.UnitTests;

public sealed class RegistryV1ValueProjectorTests : Kaleido.UnitTests.SutFixture
{
    private static RegistryV1ValueProjector CreateSut(ILogger<RegistryV1ValueProjector>? logger = null) =>
        new(logger ?? Mock.Of<ILogger<RegistryV1ValueProjector>>());

    [Fact]
    public void Describe_ListOfComplexValues_PublishesNamedPropertiesAndItemNullability()
    {
        var field = CreateSut().Describe(typeof(ComplexStep).GetProperty(nameof(ComplexStep.LineItems))
            ?? throw new InvalidOperationException("LineItems was not found."));

        Assert.Equal("lineItems", field.Id);
        Assert.True(field.Presence.Required);
        Assert.False(field.Presence.Nullable);
        Assert.Equal("array", field.Schema.Type);
        var item = Assert.IsType<ValueSchema>(field.Schema.Items);
        Assert.Equal("object", item.Type);
        Assert.True(item.Nullable);
        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, ValueDefinition>>(item.Properties);
        var code = properties["code"];
        Assert.Equal("code", code.Id);
        Assert.True(code.Presence.Required);
        Assert.False(code.Presence.Nullable);
        Assert.Equal("string", code.Schema.Type);
        Assert.Equal(2, code.Schema.MinLength);
        Assert.Equal(10, code.Schema.MaxLength);
        Assert.Equal("integer", properties["quantity"].Schema.Type);
    }

    [Fact]
    public void Describe_StringKeyedMapOfNullableComplexValues_PublishesValueShape()
    {
        var field = CreateSut().Describe(typeof(ComplexStep).GetProperty(nameof(ComplexStep.ByCode))
            ?? throw new InvalidOperationException("ByCode was not found."));

        Assert.Equal("byCode", field.Id);
        Assert.False(field.Presence.Required);
        Assert.True(field.Presence.Nullable);
        Assert.Equal("object", field.Schema.Type);
        var mapValue = Assert.IsType<ValueSchema>(field.Schema.AdditionalProperties);
        Assert.True(mapValue.Nullable);
        Assert.Contains("code", Assert.IsAssignableFrom<IReadOnlyDictionary<string, ValueDefinition>>(mapValue.Properties).Keys);
    }

    [Fact]
    public void Describe_DateTimeField_UsesTheWireDateTimeShapeInsteadOfInspectingClrInternals()
    {
        var property = typeof(BoundedStep).GetProperty(nameof(BoundedStep.RecordedUtc))
            ?? throw new InvalidOperationException("RecordedUtc was not found.");

        var field = CreateSut().Describe(property);

        Assert.Equal("string", field.Schema.Type);
        Assert.Equal("date-time", field.Schema.Format);
        Assert.Null(field.Schema.Properties);
    }

    [Fact]
    public void Describe_Bytes_PublishesLogicalBinaryRatherThanArrayOfIntegers()
    {
        var field = CreateSut().Describe(typeof(ComplexStep).GetProperty(nameof(ComplexStep.Content))
            ?? throw new InvalidOperationException("Content was not found."));

        Assert.Equal("binary", field.Schema.Type);
        Assert.Null(field.Schema.Items);
    }

    [Fact]
    public void DescribeType_TechnicalResult_DescribesNestedFields()
    {
        var result = CreateSut().DescribeType(typeof(LineItem), "result");

        Assert.Equal("result", result.Id);
        Assert.False(result.Presence.Required);
        Assert.True(result.Presence.Nullable);
        Assert.Equal("object", result.Schema.Type);
        Assert.Contains("code", Assert.IsAssignableFrom<IReadOnlyDictionary<string, ValueDefinition>>(result.Schema.Properties).Keys);
    }

    [Fact]
    public void Describe_NullableEnums_PublishNullAlongsideNamedChoicesAtEveryDepth()
    {
        var projector = CreateSut();
        var optional = projector.Describe(typeof(EnumStep).GetProperty(nameof(EnumStep.OptionalSide))
            ?? throw new InvalidOperationException("OptionalSide was not found."));
        var required = projector.Describe(typeof(EnumStep).GetProperty(nameof(EnumStep.RequiredSide))
            ?? throw new InvalidOperationException("RequiredSide was not found."));
        var items = projector.Describe(typeof(EnumStep).GetProperty(nameof(EnumStep.Sides))
            ?? throw new InvalidOperationException("Sides was not found."));
        var map = projector.Describe(typeof(EnumStep).GetProperty(nameof(EnumStep.ByName))
            ?? throw new InvalidOperationException("ByName was not found."));
        var result = projector.DescribeType(typeof(BodySide?), "result");

        Assert.True(optional.Presence.Nullable);
        Assert.Equal(["left", "right", null], optional.Schema.AllowedValues.Select(Choice));
        Assert.Equal("null", optional.Schema.AllowedValues[^1].Kind);
        Assert.False(required.Presence.Nullable);
        Assert.Equal(["left", "right"], required.Schema.AllowedValues.Select(Choice));
        var item = Assert.IsType<ValueSchema>(items.Schema.Items);
        Assert.True(item.Nullable);
        Assert.Equal(["left", "right", null], item.AllowedValues.Select(Choice));
        var value = Assert.IsType<ValueSchema>(map.Schema.AdditionalProperties);
        Assert.True(value.Nullable);
        Assert.Equal(["left", "right", null], value.AllowedValues.Select(Choice));
        Assert.True(result.Presence.Nullable);
        Assert.Equal(["left", "right", null], result.Schema.AllowedValues.Select(Choice));
    }

    private static string? Choice(AllowedValueDefinition choice) => choice.Kind is "null" ? null : choice.StringValue;

    [Fact]
    public void Describe_RecursiveBusinessType_RefusesAnIncompleteObjectDescription()
    {
        var property = typeof(ComplexStep).GetProperty(nameof(ComplexStep.Root))
            ?? throw new InvalidOperationException("Root was not found.");

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Describe(property));
    }

    [Fact]
    public void Describe_SupportedLengthAndNumericBounds_AreTypeAppropriate()
    {
        var projector = CreateSut();
        var name = projector.Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.Name))
            ?? throw new InvalidOperationException("Name was not found."));
        var tags = projector.Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.Tags))
            ?? throw new InvalidOperationException("Tags was not found."));
        var count = projector.Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.Count))
            ?? throw new InvalidOperationException("Count was not found."));

        Assert.Equal(2, name.Schema.MinLength);
        Assert.Equal(4, tags.Schema.MaxItems);
        Assert.Equal(1m, count.Schema.Minimum);
        Assert.Equal(10m, count.Schema.Maximum);
    }

    [Fact]
    public void Describe_ExclusiveRangeFlags_PublishStrictV1Bounds()
    {
        var projector = CreateSut();
        var lower = projector.Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.HigherThanOne))
            ?? throw new InvalidOperationException("HigherThanOne was not found."));
        var upper = projector.Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.LowerThanTen))
            ?? throw new InvalidOperationException("LowerThanTen was not found."));

        Assert.Null(lower.Schema.Minimum);
        Assert.Equal(1m, lower.Schema.ExclusiveMinimum);
        Assert.Equal(10m, lower.Schema.Maximum);
        Assert.Equal(1m, upper.Schema.Minimum);
        Assert.Null(upper.Schema.Maximum);
        Assert.Equal(10m, upper.Schema.ExclusiveMaximum);
    }

    [Fact]
    public void Describe_UnsupportedRegexAnnotation_WarnsWithoutAdvertisingAnUnprovenPattern()
    {
        var logger = new Mock<ILogger<RegistryV1ValueProjector>>();
        logger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true);
        var field = CreateSut(logger.Object).Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.Pattern))
            ?? throw new InvalidOperationException("Pattern was not found."));

        Assert.Null(field.Schema.Pattern);
        var warning = Assert.Single(logger.Invocations, invocation => invocation.Method.Name == nameof(ILogger.Log));
        Assert.Equal(LogLevel.Warning, warning.Arguments[0]);
    }

    [Fact]
    public void Describe_RangeOnDifferentClrOperandType_WarnsWithoutAdvertisingDifferentBounds()
    {
        var logger = new Mock<ILogger<RegistryV1ValueProjector>>();
        logger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true);
        var field = CreateSut(logger.Object).Describe(typeof(BoundedStep).GetProperty(nameof(BoundedStep.Fraction))
            ?? throw new InvalidOperationException("Fraction was not found."));

        Assert.Null(field.Schema.Minimum);
        Assert.Single(logger.Invocations, invocation => invocation.Method.Name == nameof(ILogger.Log));
    }

    [Theory]
    [InlineData("MemberId", "memberId")]
    [InlineData("URLValue", "urlValue")]
    [InlineData("ID", "id")]
    public void Name_PreservesCanonicalAcronymBoundaries(string source, string expected) =>
        Assert.Equal(expected, RegistryV1ValueProjector.Name(source));

    [Theory]
    [InlineData(nameof(ScalarStep.Id), "string", "uuid")]
    [InlineData(nameof(ScalarStep.Date), "string", "date")]
    [InlineData(nameof(ScalarStep.Time), "string", "time")]
    [InlineData(nameof(ScalarStep.Timestamp), "string", "date-time")]
    [InlineData(nameof(ScalarStep.Offset), "string", "date-time")]
    [InlineData(nameof(ScalarStep.Duration), "string", null)]
    [InlineData(nameof(ScalarStep.Flag), "boolean", null)]
    [InlineData(nameof(ScalarStep.Signed), "integer", null)]
    [InlineData(nameof(ScalarStep.Unsigned), "integer", null)]
    [InlineData(nameof(ScalarStep.Decimal), "number", null)]
    [InlineData(nameof(ScalarStep.Single), "number", null)]
    [InlineData(nameof(ScalarStep.Double), "number", null)]
    public void Describe_SupportedTypedScalarsHavePortableShapes(string member, string type, string? format)
    {
        var property = typeof(ScalarStep).GetProperty(member) ?? throw new InvalidOperationException("Property missing.");
        var definition = CreateSut().Describe(property);

        Assert.Equal(type, definition.Schema.Type);
        Assert.Equal(format, definition.Schema.Format);
        Assert.False(definition.Presence.Required);
        Assert.False(definition.Presence.Nullable);
        Assert.Null(definition.Schema.Nullable);
    }

    [Fact]
    public void Describe_RequiredNullableFieldSeparatesPresenceFromNullability()
    {
        var property = typeof(ScalarStep).GetProperty(nameof(ScalarStep.RequiredNullable))
            ?? throw new InvalidOperationException("Property missing.");
        var definition = CreateSut().Describe(property);

        Assert.True(definition.Presence.Required);
        Assert.True(definition.Presence.Nullable);
        Assert.Null(definition.Schema.Nullable);
    }

    [Theory]
    [InlineData(nameof(ScalarStep.Array), "array", "integer", false)]
    [InlineData(nameof(ScalarStep.OptionalArray), "array", "string", true)]
    [InlineData(nameof(ScalarStep.Map), "object", "boolean", false)]
    [InlineData(nameof(ScalarStep.OptionalMap), "object", "string", true)]
    public void Describe_CollectionsCarryElementNullabilitySeparatelyFromField(string member, string type, string nestedType, bool nullable)
    {
        var property = typeof(ScalarStep).GetProperty(member) ?? throw new InvalidOperationException("Property missing.");
        var definition = CreateSut().Describe(property);
        var nested = type == "array" ? definition.Schema.Items : definition.Schema.AdditionalProperties;

        Assert.Equal(type, definition.Schema.Type);
        Assert.Equal(nestedType, Assert.IsType<ValueSchema>(nested).Type);
        Assert.Equal(nullable, nested.Nullable);
        Assert.Equal(nullable, definition.Presence.Nullable);
    }

    [Theory]
    [InlineData(typeof(int[,]))]
    [InlineData(typeof(Dictionary<int, string>))]
    [InlineData(typeof(object))]
    [InlineData(typeof(EmptyShape))]
    [InlineData(typeof(CollidingShape))]
    public void DescribeType_UnsupportedAuthoringShapesFailClosed(Type type) =>
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().DescribeType(type, "result"));

    [Fact]
    public void DescribeType_NullableScalarResultDoesNotRequirePresence()
    {
        var result = CreateSut().DescribeType(typeof(int?), "result");
        Assert.False(result.Presence.Required);
        Assert.True(result.Presence.Nullable);
        Assert.Equal("integer", result.Schema.Type);
    }

    [Theory]
    [InlineData(nameof(BoundsStep.Minimum), 2, null, null, null)]
    [InlineData(nameof(BoundsStep.Maximum), null, 4, null, null)]
    [InlineData(nameof(BoundsStep.MinItems), null, null, 1, null)]
    [InlineData(nameof(BoundsStep.MaxItems), null, null, null, 3)]
    public void Describe_LengthAnnotationsApplyOnlyToSupportedStringAndArrayKinds(
        string member, int? minLength, int? maxLength, int? minItems, int? maxItems)
    {
        var property = typeof(BoundsStep).GetProperty(member) ?? throw new InvalidOperationException("Property missing.");
        var schema = CreateSut().Describe(property).Schema;
        Assert.Equal(minLength, schema.MinLength);
        Assert.Equal(maxLength, schema.MaxLength);
        Assert.Equal(minItems, schema.MinItems);
        Assert.Equal(maxItems, schema.MaxItems);
    }

    [Fact]
    public void Describe_MatchingDecimalOperandRangeIsPublished()
    {
        var property = typeof(BoundsStep).GetProperty(nameof(BoundsStep.DecimalRange))
            ?? throw new InvalidOperationException("Property missing.");
        var schema = CreateSut().Describe(property).Schema;
        Assert.Equal("number", schema.Type);
        Assert.Equal(1m, schema.Minimum);
        Assert.Equal(10m, schema.Maximum);
    }

    [Fact]
    public void Describe_LongBoundsRetainPrecisionBeyondDouble()
    {
        var property = typeof(BoundsStep).GetProperty(nameof(BoundsStep.LongRange))
            ?? throw new InvalidOperationException("Property missing.");
        var schema = CreateSut().Describe(property).Schema;
        Assert.Equal(9007199254740993m, schema.Minimum);
        Assert.Equal(9007199254740995m, schema.Maximum);
    }

    [Theory]
    [InlineData(nameof(InvalidBoundsStep.StringBounds))]
    [InlineData(nameof(InvalidBoundsStep.ArrayBounds))]
    [InlineData(nameof(InvalidBoundsStep.NumericBounds))]
    public void Describe_ContradictorySupportedBoundsRejectTheRegistration(string member)
    {
        var property = typeof(InvalidBoundsStep).GetProperty(member)
            ?? throw new InvalidOperationException("Property missing.");
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Describe(property));
    }

    [Fact]
    public void Describe_NonStringMapKeysRejectTheRegistration()
    {
        var property = typeof(InvalidBoundsStep).GetProperty(nameof(InvalidBoundsStep.NumericKeys))
            ?? throw new InvalidOperationException("Property missing.");
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Describe(property));
    }

    [Fact]
    public void Describe_DisplayAndDescriptionHints_PreserveAuthorIntent()
    {
        var projector = CreateSut();
        var display = projector.Describe(typeof(DisplayStep).GetProperty(nameof(DisplayStep.Field))
            ?? throw new InvalidOperationException("Field was not found."));
        var described = projector.Describe(typeof(DisplayStep).GetProperty(nameof(DisplayStep.Override))
            ?? throw new InvalidOperationException("Override was not found."));

        Assert.Equal(("Field name", "Displayed meaning", "Ask for field"),
            (display.DisplayName, display.Description, display.Prompt));
        Assert.Equal(("Override name", "Explicit meaning", "Ask for override"),
            (described.DisplayName, described.Description, described.Prompt));
    }

    [Fact]
    public void Describe_AnnotatedInputPublishesItemTypeButTechnicalResultDoesNot()
    {
        var projector = CreateSut();
        var property = typeof(AnnotatedInput).GetProperty(nameof(AnnotatedInput.Explanation))
            ?? throw new InvalidOperationException("Explanation was not found.");

        var input = projector.Describe(property);
        var result = projector.DescribeType(typeof(AnnotatedInput), "result");

        Assert.Equal("longText", input.ItemType);
        Assert.Equal("string", input.Schema.Type);
        Assert.Null(Assert.IsType<ValueSchema>(result.Schema).Properties?["explanation"].ItemType);
    }

    private sealed record AnnotatedInput
    {
        [InputItem(InputItemType.LongText)]
        [Description("An explanation")]
        public string Explanation { get; init; } = string.Empty;
    }

    private sealed record DisplayStep
    {
        [Display(Name = "Field name", Description = "Displayed meaning", Prompt = "Ask for field")]
        public string Field { get; init; } = string.Empty;

        [Display(Name = "Override name", Description = "Fallback meaning", Prompt = "Ask for override")]
        [Description("Explicit meaning")]
        public string Override { get; init; } = string.Empty;
    }

    private sealed record InvalidBoundsStep
    {
        [MinLength(3)]
        [MaxLength(2)]
        public string StringBounds { get; init; } = string.Empty;

        [MinLength(3)]
        [MaxLength(2)]
        public int[] ArrayBounds { get; init; } = [];

        [Range(10, 1)]
        public int NumericBounds { get; init; }

        public Dictionary<int, string> NumericKeys { get; init; } = [];
    }

    private sealed record ScalarStep
    {
        public Guid Id { get; init; }
        public DateOnly Date { get; init; }
        public TimeOnly Time { get; init; }
        public DateTime Timestamp { get; init; }
        public DateTimeOffset Offset { get; init; }
        public TimeSpan Duration { get; init; }
        public bool Flag { get; init; }
        public long Signed { get; init; }
        public ulong Unsigned { get; init; }
        public decimal Decimal { get; init; }
        public float Single { get; init; }
        public double Double { get; init; }
        public required string? RequiredNullable { get; init; }
        public int[] Array { get; init; } = [];
        public string?[]? OptionalArray { get; init; }
        public Dictionary<string, bool> Map { get; init; } = [];
        public Dictionary<string, string?>? OptionalMap { get; init; }
    }

    private sealed record EmptyShape;

    private sealed record CollidingShape
    {
        public int URL { get; init; }
        public int Url { get; init; }
    }

    private sealed record BoundsStep
    {
        [MinLength(2)]
        public string Minimum { get; init; } = string.Empty;
        [MaxLength(4)]
        public string Maximum { get; init; } = string.Empty;
        [MinLength(1)]
        public int[] MinItems { get; init; } = [];
        [MaxLength(3)]
        public int[] MaxItems { get; init; } = [];
        [Range(typeof(decimal), "1", "10")]
        public decimal DecimalRange { get; init; }
        [Range(typeof(long), "9007199254740993", "9007199254740995")]
        public long LongRange { get; init; }
    }

    private enum BodySide { Left, Right }

    private sealed record EnumStep
    {
        public BodySide? OptionalSide { get; init; }

        public BodySide RequiredSide { get; init; }

        public List<BodySide?> Sides { get; init; } = [];

        public Dictionary<string, BodySide?> ByName { get; init; } = [];
    }

    private sealed record BoundedStep
    {
        public DateTime RecordedUtc { get; init; }

        [MinLength(2)]
        public string Name { get; init; } = string.Empty;

        [MaxLength(4)]
        public string[] Tags { get; init; } = [];

        [Range(1, 10)]
        public int Count { get; init; }

        [Range(1, 10, MinimumIsExclusive = true)]
        public int HigherThanOne { get; init; }

        [Range(1, 10, MaximumIsExclusive = true)]
        public int LowerThanTen { get; init; }

        [RegularExpression("^[a-z]+$")]
        public string Pattern { get; init; } = string.Empty;

        [Range(1, 10)]
        public double Fraction { get; init; }
    }

    private sealed record ComplexStep
    {
        public required List<LineItem?> LineItems { get; init; }

        public Dictionary<string, LineItem?>? ByCode { get; init; }

        public byte[]? Content { get; init; }

        public Node? Root { get; init; }
    }

    private sealed record LineItem
    {
        [StringLength(10, MinimumLength = 2)]
        public required string Code { get; init; }

        public int Quantity { get; init; }
    }

    private sealed record Node
    {
        public Node? Next { get; init; }
    }
}

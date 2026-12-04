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

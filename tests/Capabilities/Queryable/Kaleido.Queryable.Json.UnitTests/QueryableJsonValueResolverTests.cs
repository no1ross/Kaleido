using System.Text.Json;
using Kaleido.Exceptions;

namespace Kaleido.Queryable.Json.UnitTests;

public sealed class QueryableJsonValueResolverTests : SutFixture<QueryableJsonValueResolver>
{
    protected override QueryableJsonValueResolver CreateSut() => new();

    private static JsonElement Value(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void Resolve_PreservesTypedScalarRangeAndEnumValues()
    {
        Assert.Equal((byte)255, Assert.IsType<byte>(Sut.Resolve(Value("255"), typeof(byte), "count")));
        Assert.Equal(ulong.MaxValue, Assert.IsType<ulong>(Sut.Resolve(Value("18446744073709551615"), typeof(ulong), "count")));
        Assert.Equal(123.45m, Assert.IsType<decimal>(Sut.Resolve(Value("123.45"), typeof(decimal), "amount")));
        Assert.Equal(SortDirection.Descending, Assert.IsType<SortDirection>(Sut.Resolve(Value("\"descending\""), typeof(SortDirection), "direction")));
        Assert.True(Assert.IsType<bool>(Sut.Resolve(Value("true"), typeof(bool), "flag")));
        Assert.Null(Sut.Resolve(Value("null"), typeof(Guid), "id"));
    }

    [Fact]
    public void Resolve_ParsesDatesAndRejectsOutOfRangeValuesWithoutLeakingThem()
    {
        Assert.Equal(new DateOnly(2026, 12, 5), Assert.IsType<DateOnly>(Sut.Resolve(Value("\"2026-12-05\""), typeof(DateOnly), "date")));
        Assert.Equal(Guid.Empty, Assert.IsType<Guid>(Sut.Resolve(Value("\"00000000-0000-0000-0000-000000000000\""), typeof(Guid), "id")));
        var invalid = Assert.Throws<KaleidoValidationException>(() => Sut.Resolve(Value("256"), typeof(byte), "count"));
        Assert.Equal(QueryableErrorCodes.InvalidFilterValue, invalid.Code);
        Assert.DoesNotContain("256", invalid.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, Type> OutOfRangeScalars => new()
    {
        { "128", typeof(sbyte) },
        { "32768", typeof(short) },
        { "65536", typeof(ushort) },
        { "1e30", typeof(decimal) },
    };

    [Theory]
    [MemberData(nameof(OutOfRangeScalars))]
    public void Resolve_RejectsOutOfRangeScalarsWithoutLeakingTheirValues(string json, Type target)
    {
        var failure = Assert.Throws<KaleidoValidationException>(() => Sut.Resolve(Value(json), target, "count"));

        Assert.Equal(QueryableErrorCodes.InvalidFilterValue, failure.Code);
        Assert.DoesNotContain(json, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_LeavesUnknownFieldsForNeutralValidationAndRejectsObjects()
    {
        Assert.Equal("123", Sut.Resolve(Value("123"), targetType: null, "unknown"));
        Assert.Throws<KaleidoValidationException>(() => Sut.Resolve(Value("{}"), typeof(string), "name"));
        Assert.Equal(SortDirection.Ascending, Sut.ParseDefined<SortDirection>("ascending"));
        Assert.Null(Sut.ParseDefined<SortDirection>("999"));
    }
}

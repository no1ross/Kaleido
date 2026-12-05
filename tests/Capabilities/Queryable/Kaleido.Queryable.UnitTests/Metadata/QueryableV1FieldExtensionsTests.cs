using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.UnitTests;

namespace Kaleido.Queryable.Metadata.UnitTests;

public sealed class QueryableV1FieldExtensionsTests : SutFixture
{
    [Fact]
    public void GetField_ReturnsTheSamePublishedValueByExactId()
    {
        var field = Value("memberNumber");

        Assert.Same(field, Source(field).GetField("memberNumber"));
    }

    [Fact]
    public void GetField_DoesNotUseTheClrNameOrWrongCase()
    {
        var source = Source(Value("memberNumber"));

        var exception = Assert.Throws<KaleidoValidationException>(() => source.GetField("MemberNumber"));

        Assert.Equal(QueryableErrorCodes.InvalidField, exception.Code);
        Assert.Contains("MemberNumber", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Members", exception.Message, StringComparison.Ordinal);
    }

    private static QueryableDefinition Source(params ValueDefinition[] fields) =>
        new() { Id = "Members", Fields = fields };

    private static ValueDefinition Value(string id) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = false, Nullable = false },
        Schema = new ValueSchema { Type = "string" },
    };
}

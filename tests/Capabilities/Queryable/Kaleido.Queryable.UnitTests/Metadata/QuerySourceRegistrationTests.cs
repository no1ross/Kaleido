using Kaleido.UnitTests;

namespace Kaleido.Queryable.Metadata.UnitTests;

public sealed class QuerySourceRegistrationTests : SutFixture
{
    private static QuerySourceRegistration CreateSut(QuerySourceKind kind) =>
        new(typeof(TestSource), typeof(TestContext), typeof(TestContext), typeof(EmptyQueryViewParameters), kind);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void QuerySourceRegistration_CarriesOnlyClrExecutionHandlesAndDispatchKind(int kind)
    {
        var registration = CreateSut((QuerySourceKind)kind);

        Assert.Equal(typeof(TestSource), registration.SourceType);
        Assert.Equal(typeof(TestContext), registration.QueryContextType);
        Assert.Equal(typeof(TestContext), registration.ResultType);
        Assert.Equal(typeof(EmptyQueryViewParameters), registration.ParametersType);
        Assert.Equal((QuerySourceKind)kind, registration.Kind);
        Assert.DoesNotContain(typeof(QuerySourceRegistration).GetProperties(), property => property.Name == "Metadata");
    }

    private sealed class TestContext;

    private sealed class TestSource;
}

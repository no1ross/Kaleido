using Kaleido.UnitTests;

namespace Kaleido.Queryable.Metadata.UnitTests;

public sealed class QueryViewRegistrationTests : SutFixture
{
    private static QueryViewRegistration CreateSut() =>
        new(typeof(TestView), typeof(TestContract), typeof(TestParameters), typeof(TestSource), typeof(TestContext));

    [Fact]
    public void QueryViewRegistration_CarriesOnlyClrExecutionHandles()
    {
        var registration = CreateSut();

        Assert.Equal(typeof(TestView), registration.QueryViewType);
        Assert.Equal(typeof(TestContract), registration.ViewType);
        Assert.Equal(typeof(TestParameters), registration.ViewParametersType);
        Assert.Equal(typeof(TestSource), registration.SourceType);
        Assert.Equal(typeof(TestContext), registration.QueryContextType);
        Assert.DoesNotContain(typeof(QueryViewRegistration).GetProperties(), property => property.Name == "Metadata");
    }

    private sealed class TestView;

    private sealed class TestContract;

    private sealed class TestParameters;

    private sealed class TestContext;

    private sealed class TestSource;
}

using Kaleido.Exceptions;

namespace Kaleido.Queryable.Registry.UnitTests;

public sealed class QueryViewRegistryTests : Kaleido.UnitTests.SutFixture
{
    private static QueryViewRegistry CreateSut(params Type[] viewTypes) => new(viewTypes);

    [Fact]
    public void Constructor_BuildsParameterizedViewExecutionHandles()
    {
        var registration = Assert.Single(CreateSut(typeof(TestView)).Registrations);

        Assert.Equal(typeof(TestView), registration.QueryViewType);
        Assert.Equal(typeof(TestContract), registration.ViewType);
        Assert.Equal(typeof(TestParameters), registration.ViewParametersType);
        Assert.Equal(typeof(TestSource), registration.SourceType);
        Assert.Equal(typeof(TestContext), registration.QueryContextType);
        Assert.DoesNotContain(typeof(QueryViewRegistration).GetProperties(), property => property.Name == "Metadata");
    }

    [Fact]
    public void Constructor_UsesEmptyParametersForViewWithoutParameters()
    {
        var registration = Assert.Single(CreateSut(typeof(SimpleView)).Registrations);

        Assert.Equal(typeof(EmptyQueryViewParameters), registration.ViewParametersType);
        Assert.Equal(typeof(TestContract), registration.ViewType);
    }

    [Fact]
    public void Constructor_RegistersAsyncView()
    {
        var registration = Assert.Single(CreateSut(typeof(AsyncView)).Registrations);

        Assert.Equal(typeof(TestSource), registration.SourceType);
        Assert.Equal(typeof(TestContract), registration.ViewType);
        Assert.Equal(typeof(EmptyQueryViewParameters), registration.ViewParametersType);
    }

    [Fact]
    public void Constructor_StoresMultipleViewsWithoutPublishingRules()
    {
        var registry = CreateSut(typeof(SimpleView), typeof(TestView));

        Assert.Equal(2, registry.Registrations.Count);
        Assert.Same(registry.GetRegistration(typeof(TestView)), registry.Find(typeof(TestView)));
    }

    [Fact]
    public void Constructor_WithoutViews_HasAnEmptyCatalog()
    {
        Assert.Empty(CreateSut().Registrations);
    }

    [Fact]
    public void Find_WhenTypeIsMissing_ReturnsNull()
    {
        Assert.Null(CreateSut(typeof(TestView)).Find(typeof(SimpleView)));
    }

    [Fact]
    public void GetRegistration_WhenTypeIsMissing_Throws()
    {
        var exception = Assert.Throws<KaleidoFrameworkException>(() => CreateSut(typeof(TestView)).GetRegistration(typeof(SimpleView)));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, exception.Code);
    }

    [Fact]
    public void Constructor_AViewWithoutQueryViewAttribute_FailsStartup()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(typeof(UndescribedView)));

        Assert.Equal(QueryableErrorCodes.MissingAttribute, exception.Code);
        Assert.Contains(nameof(UndescribedView), exception.Message, StringComparison.Ordinal);
    }

    private sealed class TestContext : IQueryContext;

    private sealed class TestSource : IQuerySource<TestContext>
    {
        public IQueryable<TestContext> CreateQuery(QueryExecutionContext executionContext) => Array.Empty<TestContext>().AsQueryable();
    }

    [QueryView(DisplayName = "Test View", Description = "Parameterized view")]
    private sealed class TestView : IQueryViewSource<TestSource, TestContext, TestContract, TestParameters>
    {
        public IQueryable<TestContract> CreateView(IQueryable<TestContext> query, QueryExecutionContext executionContext) =>
            Array.Empty<TestContract>().AsQueryable();
    }

    [QueryView(DisplayName = "Simple", Description = "Simple view")]
    private sealed class SimpleView : IQueryViewSource<TestSource, TestContext, TestContract>
    {
        public IQueryable<TestContract> CreateView(IQueryable<TestContext> query, QueryExecutionContext executionContext) =>
            Array.Empty<TestContract>().AsQueryable();
    }

    [QueryView(DisplayName = "Async", Description = "Async view")]
    private sealed class AsyncView : IQueryViewSourceAsync<TestSource, TestContext, TestContract>
    {
        public Task<IQueryable<TestContract>> CreateViewAsync(
            IQueryable<TestContext> query,
            QueryExecutionContext executionContext,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Array.Empty<TestContract>().AsQueryable());
    }

    private sealed class UndescribedView : IQueryViewSource<TestSource, TestContext, TestContract>
    {
        public IQueryable<TestContract> CreateView(IQueryable<TestContext> query, QueryExecutionContext executionContext) =>
            Array.Empty<TestContract>().AsQueryable();
    }

    private sealed class TestContract
    {
        public int Id { get; init; }
    }

    private sealed class TestParameters : IQueryParameters
    {
        public string Category { get; init; } = string.Empty;
    }
}

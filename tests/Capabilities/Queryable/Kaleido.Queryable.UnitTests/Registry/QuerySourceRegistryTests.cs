using Kaleido.Exceptions;

namespace Kaleido.Queryable.Registry.UnitTests;

public sealed class QuerySourceRegistryTests : Kaleido.UnitTests.SutFixture
{
    private static QuerySourceRegistry CreateSut(Type[]? local = null, Type[]? delegated = null) =>
        new(local ?? [], delegated ?? []);

    [Fact]
    public void Constructor_BuildsLocalSourceExecutionHandlesFromItsInterface()
    {
        var registration = Assert.Single(CreateSut([typeof(TestSource)]).Registrations);

        Assert.Equal(typeof(TestSource), registration.SourceType);
        Assert.Equal(typeof(TestContext), registration.QueryContextType);
        Assert.Equal(typeof(TestContext), registration.ResultType);
        Assert.Equal(typeof(EmptyQueryViewParameters), registration.ParametersType);
        Assert.Equal(QuerySourceKind.Local, registration.Kind);
    }

    [Fact]
    public void Constructor_BuildsDelegatedSourceExecutionHandlesFromItsInterface()
    {
        var registration = Assert.Single(CreateSut(delegated: [typeof(TestDelegatedSource)]).Registrations);

        Assert.Equal(typeof(TestDelegatedSource), registration.SourceType);
        Assert.Equal(typeof(TestContext), registration.QueryContextType);
        Assert.Equal(typeof(TestResult), registration.ResultType);
        Assert.Equal(typeof(TestParameters), registration.ParametersType);
        Assert.Equal(QuerySourceKind.Delegated, registration.Kind);
    }

    [Fact]
    public void Constructor_AllowsSeveralSourcesForOneQueryContext()
    {
        var registry = CreateSut([typeof(TestSource), typeof(ArchivedTestSource)]);

        Assert.Equal(2, registry.Registrations.Count);
        Assert.All(registry.Registrations, source => Assert.Equal(typeof(TestContext), source.QueryContextType));
        Assert.Same(registry.GetRegistration(typeof(ArchivedTestSource)), registry.Find(nameof(ArchivedTestSource)));
    }

    [Fact]
    public void Constructor_MixesLocalAndDelegatedExecutionWithoutPublishingTheKind()
    {
        var registry = CreateSut([typeof(TestSource)], [typeof(TestDelegatedSource)]);

        Assert.Equal(QuerySourceKind.Local, registry.GetRegistration(typeof(TestSource)).Kind);
        Assert.Equal(QuerySourceKind.Delegated, registry.GetRegistration(typeof(TestDelegatedSource)).Kind);
        Assert.DoesNotContain(typeof(QuerySourceRegistration).GetProperties(), property => property.Name == "Metadata");
    }

    [Fact]
    public void Constructor_WithoutSources_HasAnEmptyCatalog()
    {
        var registry = CreateSut();

        Assert.Empty(registry.Registrations);
        Assert.Null(registry.Find("missing"));
    }

    [Fact]
    public void Constructor_RegistersAsyncLocalSource()
    {
        var source = Assert.Single(CreateSut([typeof(AsyncSource)]).Registrations);

        Assert.Equal(QuerySourceKind.Local, source.Kind);
        Assert.Equal(typeof(TestContext), source.QueryContextType);
    }

    [Fact]
    public void FindAndGetRegistration_AreCaseInsensitiveByName()
    {
        var registry = CreateSut([typeof(TestSource)]);

        Assert.NotNull(registry.Find("TESTSOURCE"));
        Assert.Equal(typeof(TestSource), registry.GetRegistration("testsource").SourceType);
    }

    [Fact]
    public void Find_WhenTypeIsMissing_ReturnsNull()
    {
        Assert.Null(CreateSut([typeof(TestSource)]).Find(typeof(ArchivedTestSource)));
    }

    [Fact]
    public void GetRegistration_WhenNameIsMissing_Throws()
    {
        var exception = Assert.Throws<KaleidoFrameworkException>(() => CreateSut([typeof(TestSource)]).GetRegistration("missing"));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetRegistration_WhenTypeIsMissing_Throws()
    {
        var exception = Assert.Throws<KaleidoFrameworkException>(() => CreateSut([typeof(TestSource)]).GetRegistration(typeof(ArchivedTestSource)));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Contains(nameof(ArchivedTestSource), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_ASourceWithoutQuerySourceAttribute_FailsStartup()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateSut([typeof(UndescribedSource)]));

        Assert.Equal(QueryableErrorCodes.MissingAttribute, exception.Code);
        Assert.Contains(nameof(UndescribedSource), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_ADelegatedSourceWithoutAttribute_FailsStartup()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(delegated: [typeof(UndescribedDelegatedSource)]));

        Assert.Equal(QueryableErrorCodes.MissingAttribute, exception.Code);
    }

    [Fact]
    public void FindByType_ReturnsTheSameRegisteredExecutionHandle()
    {
        var registry = CreateSut([typeof(TestSource)]);
        var source = Assert.Single(registry.Registrations);

        Assert.Same(source, registry.Find(typeof(TestSource)));
        Assert.Same(source, registry.GetRegistration(typeof(TestSource)));
    }

    private sealed class TestContext : IQueryContext;

    [QuerySource(DisplayName = "Test", Description = "Local source")]
    private sealed class TestSource : IQuerySource<TestContext>
    {
        public IQueryable<TestContext> CreateQuery(QueryExecutionContext executionContext) => Array.Empty<TestContext>().AsQueryable();
    }

    [QuerySource(DisplayName = "Archive", Description = "Archived records")]
    private sealed class ArchivedTestSource : IQuerySource<TestContext>
    {
        public IQueryable<TestContext> CreateQuery(QueryExecutionContext executionContext) => Array.Empty<TestContext>().AsQueryable();
    }

    [QuerySource(DisplayName = "Async", Description = "Asynchronous source")]
    private sealed class AsyncSource : IQuerySourceAsync<TestContext>
    {
        public Task<IQueryable<TestContext>> CreateQueryAsync(QueryExecutionContext executionContext, CancellationToken cancellationToken = default) =>
            Task.FromResult(Array.Empty<TestContext>().AsQueryable());
    }

    private sealed record TestParameters(Guid ProcessId) : IQueryParameters;

    private sealed class TestResult
    {
        public string ProviderName { get; init; } = string.Empty;
    }

    [QuerySource(DisplayName = "Delegated", Description = "Delegated source")]
    private sealed class TestDelegatedSource : IDelegatedQuerySource<TestContext, TestResult, TestParameters>
    {
        public Task<QueryResult<TestResult>> ExecuteAsync(IQueryRequest<TestParameters> request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new QueryResult<TestResult>(0, 0, 0, []));
    }

    private sealed class UndescribedSource : IQuerySource<TestContext>
    {
        public IQueryable<TestContext> CreateQuery(QueryExecutionContext executionContext) => Array.Empty<TestContext>().AsQueryable();
    }

    private sealed class UndescribedDelegatedSource : IDelegatedQuerySource<TestContext, TestResult, TestParameters>
    {
        public Task<QueryResult<TestResult>> ExecuteAsync(IQueryRequest<TestParameters> request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new QueryResult<TestResult>(0, 0, 0, []));
    }
}

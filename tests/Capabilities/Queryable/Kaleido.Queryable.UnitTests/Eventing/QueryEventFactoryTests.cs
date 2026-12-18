using Kaleido.Observability;
using Kaleido.Queryable.Observability;
using Kaleido.UnitTests;

namespace Kaleido.Queryable.Eventing.UnitTests;

public sealed class QueryEventFactoryTests
    : SutFixture
{
    private readonly KaleidoServiceOptions _options = new() { ServiceName = "test-service", ServiceVersion = "1" };

    private QueryEventFactory Sut => CreateSut();

    private QueryEventFactory CreateSut(KaleidoServiceOptions? options = null) =>
        new(options ?? _options);

    [Fact]
    public void CreateQueryExecuted_WhenCorrelationIsNull_Throws()
    {
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest();
        var result = new QueryResult<TestView>(0, 0, 10, []);

        Assert.Throws<ArgumentNullException>(() =>
            Sut.CreateQueryExecuted(null!, details, request, result));
    }

    [Fact]
    public void CreateQueryExecuted_WhenDetailsIsNull_Throws()
    {
        var correlation = new KaleidoCorrelationContext();
        var request = new QueryRequest();
        var result = new QueryResult<TestView>(0, 0, 10, []);

        Assert.Throws<ArgumentNullException>(() =>
            Sut.CreateQueryExecuted(correlation, null!, request, result));
    }

    [Fact]
    public void CreateQueryExecuted_WhenRequestIsNull_Throws()
    {
        var correlation = new KaleidoCorrelationContext();
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var result = new QueryResult<TestView>(0, 0, 10, []);

        Assert.Throws<ArgumentNullException>(() =>
            Sut.CreateQueryExecuted(correlation, details, null!, result));
    }

    [Fact]
    public void CreateQueryExecuted_WhenResultIsNull_Throws()
    {
        var correlation = new KaleidoCorrelationContext();
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest();

        Assert.Throws<ArgumentNullException>(() =>
            Sut.CreateQueryExecuted<TestView>(correlation, details, request, null!));
    }

    [Fact]
    public void CreateQueryExecuted_CreatesEventWithCorrectContext()
    {
        var correlation = new KaleidoCorrelationContext { RequestId = "test-request" };
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest();
        var result = new QueryResult<TestView>(0, 0, 10, []);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, request, result);

        Assert.NotNull(envelope);
        Assert.NotNull(envelope.Context);
        Assert.Equal("test-request", envelope.Context.RequestId);
        Assert.Equal("test-service", envelope.Context.ServiceName);
        Assert.Equal("test-context", envelope.Context.QuerySourceName);
        Assert.Equal("test-view", envelope.Context.QueryViewName);
    }

    [Fact]
    public void CreateQueryExecuted_TagsTheCaller()
    {
        var correlation = new KaleidoCorrelationContext { RequestId = "test-request", CallerName = "alice", CallerId = "sub-alice" };
        var details = new QueryObservationDetails("test-context", null, true, QueryExecutionMode.LocalView);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, new QueryRequest(), new QueryResult<TestView>(0, 0, 10, []));

        Assert.Equal(new KaleidoCaller { Name = "alice", Id = "sub-alice" }, envelope.Context.Caller);
    }

    // ADR 0022: the front door (informational) and the acting application (from the principal) reach the events.
    [Fact]
    public void CreateQueryExecuted_RecordsTheOriginAndTheCallersActor()
    {
        var correlation = new KaleidoCorrelationContext { RequestId = "test-request", Origin = "mcp", OriginTool = "clinic_patient", CallerActor = "radiology", CallerChain = ["ui", "radiology"] };
        var details = new QueryObservationDetails("test-context", null, true, QueryExecutionMode.LocalView);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, new QueryRequest(), new QueryResult<TestView>(0, 0, 10, []));

        Assert.Equal(("mcp", "clinic_patient", "radiology"), (envelope.Context.Origin, envelope.Context.OriginTool, envelope.Context.CallerActor));
        Assert.Equal(["ui", "radiology"], envelope.Context.CallerChain);
    }

    [Fact]
    public void CreateQueryExecuted_CreatesEventWithCorrectData()
    {
        var correlation = new KaleidoCorrelationContext { RequestId = "test-request" };
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest();
        var results = new[] { new TestView { Id = 1, Name = "test" } };
        var result = new QueryResult<TestView>(1, 0, 10, results);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, request, result);

        Assert.NotNull(envelope);
        Assert.NotNull(envelope.Event);
        Assert.Equal("test-context", envelope.Event.QuerySourceName);
        Assert.Equal("test-view", envelope.Event.QueryViewName);
        Assert.False(envelope.Event.IsDirectQuery);
        Assert.Equal(1, envelope.Event.TotalCount);
        Assert.Equal(1, envelope.Event.ReturnedCount);
        Assert.Equal(10, envelope.Event.PageSize);
        Assert.Equal(0, envelope.Event.Offset);
    }

    [Fact]
    public void CreateQueryExecuted_WhenDirectQuery_SetsIsDirectQueryTrue()
    {
        var correlation = new KaleidoCorrelationContext();
        var details = new QueryObservationDetails("test-context", "test-view", true, QueryExecutionMode.DirectSource);
        var request = new QueryRequest();
        var result = new QueryResult<TestView>(0, 0, 10, []);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, request, result);

        Assert.True(envelope.Event.IsDirectQuery);
    }

    [Fact]
    public void CreateQueryExecuted_WhenNoSearchText_SetsSearchTextNull()
    {
        var correlation = new KaleidoCorrelationContext();
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest { Query = new QueryBody() };
        var result = new QueryResult<TestView>(0, 0, 10, []);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, request, result);

        Assert.Null(envelope.Event.SearchText);
    }

    [Fact]
    public void CreateQueryExecuted_WhenNoSort_SetsSortCountZero()
    {
        var correlation = new KaleidoCorrelationContext();
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest { Query = new QueryBody() };
        var result = new QueryResult<TestView>(0, 0, 10, []);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, request, result);

        Assert.Equal(0, envelope.Event.SortCount);
    }

    [Fact]
    public void CreateQueryExecuted_WhenNoFilter_SetsFilterProvidedFalse()
    {
        var correlation = new KaleidoCorrelationContext();
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request = new QueryRequest { Query = new QueryBody() };
        var result = new QueryResult<TestView>(0, 0, 10, []);

        var envelope = Sut.CreateQueryExecuted<TestView>(correlation, details, request, result);

        Assert.False(envelope.Event.FilterProvided);
    }

    [Fact]
    public void CreateQueryExecuted_WithSearchSortAndFilter_SummarizesThem()
    {
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);
        var request =
            new QueryRequest
            {
                Query = new QueryBody(
                    SearchText: "smith",
                    Filter: new QueryFilterNode(new QueryFilterCondition(nameof(TestView.Name), FilterOperator.Equals, ["test"]), null),
                    Sort: [new QuerySort(nameof(TestView.Name), SortDirection.Ascending), new QuerySort(nameof(TestView.Id), SortDirection.Descending)])
            };

        var envelope = Sut.CreateQueryExecuted<TestView>(new KaleidoCorrelationContext(), details, request, new QueryResult<TestView>(0, 0, 10, []));

        Assert.Equal("smith", envelope.Event.SearchText);
        Assert.Equal(2, envelope.Event.SortCount);
        Assert.True(envelope.Event.FilterProvided);
    }

    private sealed class TestView
    {
        public int Id { get; init; }
        public string Name { get; init; } = string.Empty;
    }

    // #552: a query event names the service's version, so versions publishing to one stream stay apart.
    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public void CreateQueryExecuted_CarriesTheServiceVersion(string version)
    {
        var details = new QueryObservationDetails("test-context", "test-view", false, QueryExecutionMode.DelegatedSource);

        var envelope = CreateSut(_options with { ServiceVersion = version })
            .CreateQueryExecuted(new KaleidoCorrelationContext(), details, new QueryRequest(), new QueryResult<TestView>(0, 0, 10, []));

        Assert.Equal(version, envelope.Context.ServiceVersion);
    }
}

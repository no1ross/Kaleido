using Kaleido.Queryable.Observability;

namespace Kaleido.Queryable.Eventing;

internal interface IQueryEventFactory
{
    KaleidoEventEnvelope<QueryExecuted, QueryableEventContext> CreateQueryExecuted<TView>(
        KaleidoCorrelationContext correlation,
        QueryObservationDetails details,
        IQueryRequest request,
        QueryResult<TView> result)
        where TView : class;
}

internal sealed class QueryEventFactory(
    KaleidoServiceOptions serviceOptions)
    : IQueryEventFactory
{
    public KaleidoEventEnvelope<QueryExecuted, QueryableEventContext> CreateQueryExecuted<TView>(
        KaleidoCorrelationContext correlation,
        QueryObservationDetails details,
        IQueryRequest request,
        QueryResult<TView> result)
        where TView : class
    {
        ArgumentNullException.ThrowIfNull(correlation);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);

        var @event = new QueryExecuted
        {
            OccurredOn = DateTimeOffset.UtcNow,
            QuerySourceName = details.QuerySourceName,
            QueryViewName = details.QueryViewName,
            IsDirectQuery = details.IsDirectQuery,
            ExecutionMode = details.ExecutionMode.ToString(),
            Request = request,
            TotalCount = result.TotalCount,
            ReturnedCount = result.Results.Count,
            PageSize = result.PageSize,
            Offset = result.Offset,
            Records = result.Results.Cast<object?>().ToArray(),
            SearchText = request.Query?.SearchText,
            SortCount = request.Query?.Sort?.Count ?? 0,
            FilterProvided = request.Query?.Filter is not null,
            ViewParameters = request.ViewParameters,
        };

        var context = new QueryableEventContext
        {
            RequestId = correlation.RequestId,
            ServiceName = serviceOptions.ServiceName,
            ServiceVersion = serviceOptions.ServiceVersion,
            ProcessId = correlation.ProcessId,
            CallingStepName = correlation.CallingStepName,
            QuerySourceName = details.QuerySourceName,
            QueryViewName = details.QueryViewName,
            ProcessorInstanceId = serviceOptions.InstanceId.ToString(),
            CallingProcessorName = correlation.CallingProcessorName,
            Caller = correlation.Caller,
            CallerActor = correlation.CallerActor,
            CallerChain = correlation.CallerChain,
            Origin = correlation.Origin,
            OriginTool = correlation.OriginTool,
        };

        return new KaleidoEventEnvelope<QueryExecuted, QueryableEventContext>
        {
            EventType = QueryableEventTypes.QueryExecuted,
            Context = context,
            Event = @event,
        };
    }
}

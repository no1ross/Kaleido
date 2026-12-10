using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Hosting.Http.FunctionalTests.Scenarios;
using GrpcQueryRequest = Kaleido.Queryable.Grpc.V1.QueryRequestV1;

namespace Kaleido.Grpc.FunctionalTests;

internal sealed class QueryableSpikeService(IQueryableService queryable) : KaleidoQueryable.KaleidoQueryableBase
{
    public override async Task<QueryReplyV1> Query(GrpcQueryRequest request, ServerCallContext context)
    {
        if (request.Source != nameof(CatalogSource) || request.View.Length != 0)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Unknown query source."));
        }

        var result = await queryable.QueryAsync<CatalogSource, CatalogRecord>(
            new Kaleido.Queryable.Query.QueryRequest(), context.CancellationToken);
        var reply = new QueryReplyV1
        {
            TotalCount = result.TotalCount,
            Offset = result.Offset,
            PageSize = result.PageSize,
        };
        reply.Rows.Add(result.Results.Select(record => new QueryRowV1
        {
            ValueJson = ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(record, JsonSerializerOptions.Web)),
        }));
        return reply;
    }
}

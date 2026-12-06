using Grpc.Core;
using Kaleido.Observability;
using Microsoft.AspNetCore.Authorization;
using Moq.Protected;

namespace Kaleido.Queryable.Grpc.Server.UnitTests;

public sealed class KaleidoQueryableGrpcServiceTests : SutFixture
{
    private readonly Mock<IQueryableService> queryable = new();
    private readonly Mock<IQuerySourceRegistry> sources = new();
    private readonly Mock<IQueryViewRegistry> views = new();
    private readonly Mock<IQueryableV1Definitions> definitions = new();
    private readonly Mock<IQueryableGrpcRequestMapper> mapper = new();

    private KaleidoQueryableGrpcService CreateSut() => new(queryable.Object, sources.Object, views.Object,
        definitions.Object, mapper.Object, new KaleidoServerOptions { AuthorizationMode = KaleidoAuthorizationMode.Authenticated },
        new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" }, Mock.Of<IAuthorizationService>(),
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>());

    [Fact]
    public async Task Query_RejectsUnknownSourcesBeforeInvokingTheNeutralRuntime()
    {
        sources.SetupGet(x => x.Registrations).Returns([]);
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);

        var reply = await CreateSut().Query(new QueryRequestV1 { Source = "missing" }, call.Object);

        Assert.Empty(reply.Rows);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == QueryableErrorCodes.SourceNotFound);
        queryable.VerifyNoOtherCalls();
    }
}

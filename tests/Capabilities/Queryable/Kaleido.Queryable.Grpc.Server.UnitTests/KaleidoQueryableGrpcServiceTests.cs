using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Grpc.Server.Authorization;
using Kaleido.Observability;
using Kaleido.Queryable.Metadata;
using Microsoft.AspNetCore.Http;
using Moq.Protected;

namespace Kaleido.Queryable.Grpc.Server.UnitTests;

public sealed class KaleidoQueryableGrpcServiceTests : SutFixture
{
    private readonly Mock<IQueryableService> queryable = new();
    private readonly Mock<IQuerySourceRegistry> sources = new();
    private readonly Mock<IQueryViewRegistry> views = new();
    private readonly Mock<IQueryableV1Definitions> definitions = new();
    private readonly Mock<IQueryableGrpcRequestMapper> mapper = new();
    private readonly Mock<IKaleidoGrpcCorrelation> grpcCorrelation = new();

    private KaleidoQueryableGrpcService CreateSut() => new(queryable.Object, sources.Object, views.Object,
        definitions.Object, mapper.Object, new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        Mock.Of<IKaleidoGrpcAuthorizer>(),
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>(),
        grpcCorrelation.Object);

    private Mock<ServerCallContext> CreateCall()
    {
        grpcCorrelation.Setup(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(), It.IsAny<System.Security.Claims.ClaimsPrincipal>(),
            It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .Returns(new KaleidoCorrelationContext { RequestId = "request" });
        var http = new DefaultHttpContext { RequestServices = Mock.Of<IServiceProvider>() };
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
            .Returns(new Dictionary<object, object> { ["__HttpContext"] = http });
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("RequestHeadersCore").Returns([]);
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);
        return call;
    }

    [Fact]
    public async Task Query_RejectsUnknownSourcesBeforeInvokingTheNeutralRuntime()
    {
        sources.SetupGet(x => x.Registrations).Returns([]);
        var call = CreateCall();

        var reply = await CreateSut().Query(new QueryRequestV1 { Source = "missing" }, call.Object);

        Assert.Empty(reply.Rows);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == QueryableErrorCodes.SourceNotFound);
        queryable.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Query_EnforcesTheMatchedViewsAccessInsteadOfUsingTheSourcesOrAnotherViewsAccess()
    {
        sources.SetupGet(x => x.Registrations).Returns(
            [new QuerySourceRegistration(typeof(object), typeof(object), typeof(object), typeof(object), QuerySourceKind.Local)]);
        definitions.Setup(x => x.Source(typeof(object))).Returns(new QueryableDefinition { Id = "Catalog" });
        views.SetupGet(x => x.Registrations).Returns(
        [
            new QueryViewRegistration(typeof(string), typeof(object), typeof(object), typeof(string), typeof(object)),
            new QueryViewRegistration(typeof(long), typeof(object), typeof(object), typeof(object), typeof(object)),
            new QueryViewRegistration(typeof(int), typeof(object), typeof(object), typeof(object), typeof(object)),
        ]);
        definitions.Setup(x => x.View(typeof(long))).Returns(new QueryableViewDefinition
        {
            Id = "Other",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
        });
        definitions.Setup(x => x.View(typeof(int))).Returns(new QueryableViewDefinition
        {
            Id = "Recent",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
        });
        var call = CreateCall();

        var reply = await CreateSut().Query(new QueryRequestV1 { Source = "Catalog", View = "Recent" }, call.Object);

        Assert.Empty(reply.Rows);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == QueryableErrorCodes.AccessDenied);
        queryable.VerifyNoOtherCalls();
        mapper.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Query_RejectsUnknownViewsOfARegisteredSourceBeforeInvokingTheNeutralRuntime()
    {
        sources.SetupGet(x => x.Registrations).Returns(
            [new QuerySourceRegistration(typeof(object), typeof(object), typeof(object), typeof(object), QuerySourceKind.Local)]);
        definitions.Setup(x => x.Source(typeof(object))).Returns(new QueryableDefinition { Id = "Catalog" });
        views.SetupGet(x => x.Registrations).Returns([]);
        var call = CreateCall();

        var reply = await CreateSut().Query(new QueryRequestV1 { Source = "Catalog", View = "missing" }, call.Object);

        Assert.Empty(reply.Rows);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == QueryableErrorCodes.ViewNotFound);
        queryable.VerifyNoOtherCalls();
    }
}

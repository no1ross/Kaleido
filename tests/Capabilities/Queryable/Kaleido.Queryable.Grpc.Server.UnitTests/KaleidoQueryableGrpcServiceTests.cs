using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Grpc.Server.Authorization;
using Kaleido.Observability;
using Kaleido.Queryable.Metadata;
using Kaleido.Registry;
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

    private KaleidoQueryableGrpcService CreateSut(IKaleidoGrpcAuthorizer? authorizer = null) => new(queryable.Object, sources.Object, views.Object,
        definitions.Object, mapper.Object, new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        authorizer ?? Mock.Of<IKaleidoGrpcAuthorizer>(),
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>(),
        grpcCorrelation.Object);

    private Mock<ServerCallContext> CreateCall(Guid? processId = null)
    {
        grpcCorrelation.Setup(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(), It.IsAny<System.Security.Claims.ClaimsPrincipal>(),
            It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .Returns(new KaleidoCorrelationContext { RequestId = "request", ProcessId = processId });
        var http = new DefaultHttpContext { RequestServices = Mock.Of<IServiceProvider>() };
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
            .Returns(new Dictionary<object, object> { ["__HttpContext"] = http });
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("RequestHeadersCore").Returns([]);
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);
        return call;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IsEnforced_ReflectsTheHostPolicyForCallerFilteredDiscovery(bool enforced)
    {
        var authorizer = new Mock<IKaleidoGrpcAuthorizer>();
        authorizer.SetupGet(x => x.IsEnforced).Returns(enforced);

        Assert.Equal(enforced, CreateSut(authorizer.Object).IsEnforced);
    }

    [Fact]
    public async Task Query_EchoesValidatedProcessCorrelationEvenForAnUnknownSource()
    {
        sources.SetupGet(x => x.Registrations).Returns([]);
        var processId = Guid.NewGuid();
        var call = CreateCall(processId);

        await CreateSut().Query(new QueryRequestV1 { Source = "missing" }, call.Object);

        Assert.Contains(call.Object.ResponseTrailers, entry => entry.Key == KaleidoGrpcMetadataNames.ProcessId
            && entry.Value == processId.ToString("D"));
        queryable.VerifyNoOtherCalls();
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

    [Theory]
    [InlineData(65_000, false)]
    [InlineData(65_536, true)]
    public async Task Query_EnforcesTheDynamicRowSizeLimitWithoutTruncatingRows(int length, bool exceedsLimit)
    {
        sources.SetupGet(x => x.Registrations).Returns(
            [new QuerySourceRegistration(typeof(Row), typeof(Row), typeof(Row), typeof(object), QuerySourceKind.Local)]);
        definitions.Setup(x => x.Source(typeof(Row))).Returns(new QueryableDefinition { Id = "Catalog" });
        views.SetupGet(x => x.Registrations).Returns([]);
        var authorizer = new Mock<IKaleidoGrpcAuthorizer>();
        authorizer.Setup(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, It.IsAny<System.Security.Claims.ClaimsPrincipal>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        queryable.Setup(x => x.QueryAsync<Row, Row>(It.IsAny<IQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResult<Row>(1, 0, 10, [new Row(new string('x', length))]));
        var call = CreateCall();

        if (exceedsLimit)
        {
            var failure = await Assert.ThrowsAsync<KaleidoFrameworkException>(() => CreateSut(authorizer.Object).Query(
                new QueryRequestV1 { Source = "Catalog" }, call.Object));
            Assert.Equal(FrameworkErrorCodes.InvalidHandlerResult, failure.Code);
        }
        else
        {
            var reply = await CreateSut(authorizer.Object).Query(new QueryRequestV1 { Source = "Catalog" }, call.Object);
            Assert.Single(reply.Rows);
            Assert.Contains(new string('x', length), reply.Rows[0].ValueJson.ToStringUtf8(), StringComparison.Ordinal);
        }
    }

    private sealed record Row(string Value);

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

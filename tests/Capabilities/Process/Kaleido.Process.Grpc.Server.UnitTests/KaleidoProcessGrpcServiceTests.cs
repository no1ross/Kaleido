using System.Security.Claims;
using Grpc.Core;
using Kaleido.Exceptions;
using Kaleido.Grpc;
using Microsoft.AspNetCore.Http;
using Kaleido.Observability;
using Kaleido.Process.Storage;
using Moq.Protected;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class KaleidoProcessGrpcServiceTests : SutFixture
{
    private readonly Mock<IProcessorRuntime> runtime = new();
    private readonly Mock<IProcessContextStore> contextStore = new();
    private readonly Mock<IProcessV1ProtoMapper> mapper = new();
    private readonly Mock<IProcessGrpcInputMapper> input = new();
    private readonly Mock<IProcessGrpcAccess> access = new();
    private readonly Mock<IProcessGrpcIdempotency> idempotency = new();
    private readonly Mock<IKaleidoGrpcCorrelation> grpcCorrelation = new();

    private KaleidoProcessGrpcService CreateSut() => new(runtime.Object, contextStore.Object, mapper.Object,
        input.Object, access.Object, idempotency.Object,
        new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>(),
        grpcCorrelation.Object);

    [Fact]
    public async Task Execute_RejectsInvalidTypedInputBeforeAdmission()
    {
        StampCorrelation();
        var request = new ProcessExecuteRequestV1();
        input.Setup(x => x.FromWire(request))
            .Throws(new KaleidoValidationException(ProcessorErrorCodes.InvalidRequest, "Invalid step input."));
        var call = CreateCall();

        var reply = await CreateSut().Execute(request, call.Object);

        Assert.Null(reply.Result);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.InvalidRequest);
        idempotency.VerifyNoOtherCalls();
        runtime.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetState_RejectsUnauthorizedReadsWithoutAccessingTheStore(bool authenticated)
    {
        StampCorrelation();
        var http = new DefaultHttpContext { RequestServices = Mock.Of<IServiceProvider>() };
        if (authenticated)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        }
        access.Setup(x => x.AuthorizeStateAsync(http.User, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KaleidoAuthorizationException("process state", authenticated));
        var call = CreateCall(http);

        var reply = await CreateSut().GetState(new ProcessStateRequestV1 { ProcessId = Guid.NewGuid().ToString("D") }, call.Object);

        Assert.Null(reply.Snapshot);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.NotPermitted);
        contextStore.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetState_ReturnsNotFoundForAnAuthorizedMissingProcess()
    {
        StampCorrelation();
        var call = CreateCall();
        var id = Guid.NewGuid();

        var reply = await CreateSut().GetState(new ProcessStateRequestV1 { ProcessId = id.ToString("D") }, call.Object);

        Assert.Null(reply.Snapshot);
        contextStore.Verify(x => x.LoadAsync(new ProcessKey("clinic", "1", id), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.ProcessNotFound);
    }

    [Fact]
    public async Task Execute_RejectsInvalidCorrelationBeforeAuthorizationOrExecution()
    {
        grpcCorrelation.Setup(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .Throws(new KaleidoValidationException(ProcessorErrorCodes.InvalidRequest, "Invalid correlation metadata."));
        var call = CreateCall();

        var reply = await CreateSut().Execute(new ProcessExecuteRequestV1(), call.Object);

        Assert.Null(reply.Result);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.InvalidRequest);
        access.VerifyNoOtherCalls();
        runtime.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetState_RejectsInvalidCorrelationBeforeAuthorizationOrStoreAccess()
    {
        grpcCorrelation.Setup(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .Throws(new KaleidoValidationException(ProcessorErrorCodes.InvalidRequest, "Invalid correlation metadata."));
        var call = CreateCall();

        var reply = await CreateSut().GetState(new ProcessStateRequestV1 { ProcessId = Guid.NewGuid().ToString("D") }, call.Object);

        Assert.Null(reply.Snapshot);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.InvalidRequest);
        access.VerifyNoOtherCalls();
        contextStore.VerifyNoOtherCalls();
    }

    private void StampCorrelation() => grpcCorrelation.Setup(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(),
        It.IsAny<ClaimsPrincipal>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
        .Returns(new KaleidoCorrelationContext { RequestId = "request" });

    private static Mock<ServerCallContext> CreateCall(DefaultHttpContext? http = null)
    {
        http ??= new DefaultHttpContext { RequestServices = Mock.Of<IServiceProvider>() };
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
            .Returns(new Dictionary<object, object> { ["__HttpContext"] = http });
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("RequestHeadersCore").Returns([]);
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);
        return call;
    }

    [Fact]
    public async Task GetState_RejectsMalformedIdentifiersBeforeAnyStoreRead()
    {
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);

        var response = await CreateSut().GetState(new ProcessStateRequestV1 { ProcessId = "invalid" }, call.Object);

        Assert.Null(response.Snapshot);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.InvalidRequest);
        contextStore.VerifyNoOtherCalls();
    }
}

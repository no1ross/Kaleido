using Grpc.Core;
using Kaleido.Grpc;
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

    private KaleidoProcessGrpcService CreateSut() => new(runtime.Object, contextStore.Object, mapper.Object,
        input.Object, access.Object, idempotency.Object,
        new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>(),
        Mock.Of<IKaleidoGrpcCorrelation>());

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

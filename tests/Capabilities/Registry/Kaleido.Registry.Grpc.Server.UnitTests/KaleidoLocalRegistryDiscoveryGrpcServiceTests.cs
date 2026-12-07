using Grpc.Core;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Registry.Grpc.V1;
using Moq.Protected;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class KaleidoLocalRegistryDiscoveryGrpcServiceTests : SutFixture
{
    private readonly Mock<IKaleidoLocalRegistrySnapshot> snapshot = new();
    private readonly Mock<IRegistryV1ProtoMapper> mapper = new();
    private readonly Mock<IRegistryCallerAccessEvaluator> evaluator = new();

    private KaleidoLocalRegistryDiscoveryGrpcService CreateSut() => new(snapshot.Object, mapper.Object,
        evaluator.Object, Mock.Of<IKaleidoGrpcCorrelation>(), Mock.Of<IKaleidoInboundCallerAccessor>(),
        Mock.Of<IKaleidoCorrelationContextInitializer>());

    [Fact]
    public async Task Discover_RejectsUnsupportedVersionsWithoutReturningThePrivateCatalog()
    {
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);

        var reply = await CreateSut().Discover(new RegistryReadRequest { ContractVersion = "2.0" }, call.Object);

        Assert.Null(reply.Document);
        Assert.Contains(call.Object.ResponseTrailers, item => item.Key == "kaleido-error-code"
            && item.Value == RegistryErrorCodes.UnsupportedContractVersion);
        snapshot.VerifyNoOtherCalls();
    }
}

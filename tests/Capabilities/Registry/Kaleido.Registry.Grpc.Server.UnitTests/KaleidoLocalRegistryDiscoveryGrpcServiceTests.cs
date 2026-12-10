using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Registry.Grpc.V1;
using Microsoft.AspNetCore.Http;
using Moq.Protected;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class KaleidoLocalRegistryDiscoveryGrpcServiceTests : SutFixture
{
    private readonly Mock<IKaleidoLocalRegistrySnapshot> snapshot = new();
    private readonly Mock<IRegistryV1ProtoMapper> mapper = new();
    private readonly Mock<IRegistryCallerAccessEvaluator> evaluator = new();
    private readonly Mock<IKaleidoGrpcCorrelation> grpcCorrelation = new();

    private KaleidoLocalRegistryDiscoveryGrpcService CreateSut() => new(snapshot.Object, mapper.Object,
        evaluator.Object, grpcCorrelation.Object, Mock.Of<IKaleidoInboundCallerAccessor>(),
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

    [Theory]
    [InlineData(null, "other", false)]
    [InlineData("revision", "other", false)]
    [InlineData("revision", "revision", true)]
    public async Task Discover_UsesConditionalRevisionOnlyWhenTheFilteredViewHasOne(
        string? revision, string requested, bool unchanged)
    {
        var document = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = revision },
            Diagnostics = new RegistryDiagnostics(),
        };
        snapshot.Setup(x => x.Document()).Returns(document);
        mapper.Setup(x => x.ToWire(document)).Returns(new RegistryDocumentV1());
        grpcCorrelation.Setup(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(), It.IsAny<System.Security.Claims.ClaimsPrincipal>(),
            It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
            .Returns(new KaleidoCorrelationContext { RequestId = "request" });
        var http = new DefaultHttpContext { RequestServices = Mock.Of<IServiceProvider>() };
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
            .Returns(new Dictionary<object, object> { ["__HttpContext"] = http });
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("RequestHeadersCore").Returns([]);
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);

        var reply = await CreateSut().Discover(new RegistryReadRequest { Revision = requested }, call.Object);

        Assert.Equal(revision ?? string.Empty, reply.Revision);
        Assert.Equal(unchanged, reply.NotModified);
        Assert.Equal(!unchanged, reply.Document is not null);
        grpcCorrelation.Verify(x => x.Read(It.IsAny<global::Grpc.Core.Metadata>(), It.IsAny<System.Security.Claims.ClaimsPrincipal>(),
            It.IsAny<string>(), true, It.IsAny<Guid?>()), Times.Once);
        mapper.Verify(x => x.ToWire(document), unchanged ? Times.Never : Times.Once);
    }
}

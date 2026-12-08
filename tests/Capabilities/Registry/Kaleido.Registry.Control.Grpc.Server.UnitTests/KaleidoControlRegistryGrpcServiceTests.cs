using System.Security.Claims;
using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Registry.Grpc;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Registry.Server;
using Kaleido.Server;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Moq.Protected;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class KaleidoControlRegistryGrpcServiceTests : SutFixture
{
    private readonly Mock<IControlRegistry> control = new();
    private readonly Mock<IKaleidoRegistrySource> registry = new();
    private readonly Mock<IRegistryStatusReader> status = new();
    private readonly Mock<IRegistryV1ProtoMapper> mapper = new();
    private readonly Mock<IAuthorizationService> authorization = new();

    private KaleidoControlRegistryGrpcService CreateSut(KaleidoAuthorizationMode mode = KaleidoAuthorizationMode.None) =>
        new(control.Object, registry.Object, status.Object,
        mapper.Object, new KaleidoRegistryOptions { RegistrantPolicy = "registrant", ReaderPolicy = "reader" },
        new KaleidoServerOptions { AuthorizationMode = mode }, authorization.Object,
        Mock.Of<IRegistryCallerAccessEvaluator>(), Mock.Of<IKaleidoGrpcCorrelation>(),
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>());

    [Theory]
    [InlineData("Register")]
    [InlineData("Heartbeat")]
    [InlineData("Deregister")]
    [InlineData("GetCapabilities")]
    [InlineData("GetAvailability")]
    [InlineData("GetStatus")]
    public async Task AppOnlyControlAndHydration_RejectUnauthorisedCallsEvenWithoutEndpointMiddleware(string operation)
    {
        authorization.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Failed());
        var call = CreateCall();
        var sut = CreateSut(KaleidoAuthorizationMode.Authenticated);
        switch (operation)
        {
            case "Register": await sut.Register(new RegistryRegistrationV1(), call.Object); break;
            case "Heartbeat": await sut.Heartbeat(new RegistryHeartbeatRequestV1(), call.Object); break;
            case "Deregister": await sut.Deregister(new RegistryDeregisterRequestV1(), call.Object); break;
            case "GetCapabilities": await sut.GetCapabilities(new RegistryReadRequest(), call.Object); break;
            case "GetAvailability": await sut.GetAvailability(new RegistryReadRequest(), call.Object); break;
            case "GetStatus": await sut.GetStatus(new RegistryReadRequest(), call.Object); break;
        }

        Assert.Equal(StatusCode.PermissionDenied, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == (operation is "Register" or "Heartbeat" or "Deregister"
                ? RegistryErrorCodes.RegistrantNotAllowed : RegistryErrorCodes.ReaderNotAllowed));
        control.VerifyNoOtherCalls();
        registry.VerifyNoOtherCalls();
        status.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetRegistry_UsesTheNeutralAuthorityDocumentAndRevision()
    {
        var document = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero), Revision = "r1" },
            Diagnostics = new RegistryDiagnostics(),
        };
        var wire = new RegistryDocumentV1();
        registry.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document);
        mapper.Setup(x => x.ToWire(document)).Returns(wire);

        var reply = await CreateSut().GetRegistry(new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, Mock.Of<ServerCallContext>());

        Assert.Same(wire, reply.Document);
        Assert.Equal("r1", reply.Revision);
        mapper.Verify(x => x.ToWire(document), Times.Once);
    }

    [Fact]
    public async Task GetRegistry_UnchangedRevisionSkipsSerialization()
    {
        registry.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = "r1" },
            Diagnostics = new RegistryDiagnostics(),
        });

        var reply = await CreateSut().GetRegistry(new RegistryReadRequest { Revision = "r1" }, Mock.Of<ServerCallContext>());

        Assert.True(reply.NotModified);
        Assert.Null(reply.Document);
        mapper.Verify(x => x.ToWire(It.IsAny<RegistryDocument>()), Times.Never);
    }

    private static Mock<ServerCallContext> CreateCall()
    {
        var context = new DefaultHttpContext { User = new ClaimsPrincipal() };
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
            .Returns(new Dictionary<object, object> { ["__HttpContext"] = context });
        call.Protected().SetupGet<Metadata>("ResponseTrailersCore").Returns([]);
        var status = new Status(StatusCode.OK, string.Empty);
        call.Protected().SetupSet<Status>("StatusCore", ItExpr.IsAny<Status>()).Callback(value => status = value);
        call.Protected().SetupGet<Status>("StatusCore").Returns(() => status);
        return call;
    }
}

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
    private readonly Mock<IKaleidoGrpcCorrelation> grpcCorrelation = new();

    private KaleidoControlRegistryGrpcService CreateSut(KaleidoAuthorizationMode mode = KaleidoAuthorizationMode.None) =>
        new(control.Object, registry.Object, status.Object,
        mapper.Object, new KaleidoRegistryOptions { RegistrantPolicy = "registrant", ReaderPolicy = "reader" },
        new KaleidoServerOptions { AuthorizationMode = mode }, authorization.Object,
        Mock.Of<IRegistryCallerAccessEvaluator>(), grpcCorrelation.Object,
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

    [Theory]
    [InlineData("azp")]
    [InlineData("appid")]
    [InlineData("sub")]
    [InlineData(ClaimTypes.NameIdentifier)]
    public async Task Register_UsesOnlyAuthenticatedIdentityClaimsAndDistinctRoles(string identityClaim)
    {
        var principal = new ClaimsPrincipal([
            new ClaimsIdentity([
                new Claim(identityClaim, "clinic"),
                new Claim(ClaimTypes.Role, "registrant"),
                new Claim(ClaimTypes.Role, "registrant"),
            ], "test"),
            new ClaimsIdentity([new Claim(ClaimTypes.Role, "untrusted")]),
        ]);
        var registration = new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Service = new ServiceReference { Name = "clinic", Version = "1" },
            BuildVersion = "1.0",
            InstanceId = Guid.NewGuid(),
        };
        mapper.Setup(x => x.FromWire(It.IsAny<RegistryRegistrationV1>())).Returns(registration);
        RegistryCaller? observed = null;
        control.Setup(x => x.RegisterAsync(registration, It.IsAny<RegistryCaller>(), It.IsAny<CancellationToken>()))
            .Callback<RegistryRegistration, RegistryCaller, CancellationToken>((_, caller, _) => observed = caller)
            .ReturnsAsync(RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, "invalid"));
        var call = CreateCall(principal);

        await CreateSut().Register(new RegistryRegistrationV1(), call.Object);

        Assert.Equal("clinic", Assert.IsType<RegistryCaller>(observed).Id);
        Assert.Equal("registrant", Assert.Single(observed.Roles));
        Assert.Equal(StatusCode.InvalidArgument, call.Object.Status.StatusCode);
        Assert.Equal("invalid", call.Object.Status.Detail);
    }

    [Theory]
    [InlineData((int)RegistryAnswerKind.NotAllowed, StatusCode.PermissionDenied)]
    [InlineData((int)RegistryAnswerKind.Unknown, StatusCode.NotFound)]
    [InlineData((int)RegistryAnswerKind.Leased, StatusCode.Internal)]
    public async Task Register_FailedAuthorityOutcomeMapsItsGrpcStatusAndSafeCode(int kind, StatusCode expected)
    {
        var registration = new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Service = new ServiceReference { Name = "clinic", Version = "1" },
            BuildVersion = "1.0",
            InstanceId = Guid.NewGuid(),
        };
        mapper.Setup(x => x.FromWire(It.IsAny<RegistryRegistrationV1>())).Returns(registration);
        control.Setup(x => x.RegisterAsync(registration, It.IsAny<RegistryCaller>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RegistryAnswer((RegistryAnswerKind)kind));
        var call = CreateCall();

        await CreateSut().Register(new RegistryRegistrationV1(), call.Object);

        Assert.Equal(expected, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, item => item.Key == "kaleido-error-code"
            && item.Value == RegistryErrorCodes.InvalidRegistration);
    }

    [Theory]
    [InlineData((int)RegistryAnswerKind.NotAllowed, StatusCode.PermissionDenied)]
    [InlineData((int)RegistryAnswerKind.Unknown, StatusCode.NotFound)]
    public async Task Deregister_PropagatesFailedAuthorityOutcomesWithoutClaimingRemoval(int kind, StatusCode expected)
    {
        var instanceId = Guid.NewGuid();
        var contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
        mapper.Setup(x => x.FromWire(It.IsAny<RegistryDeregisterRequestV1>())).Returns((contract, instanceId));
        control.Setup(x => x.DeregisterAsync(instanceId, It.IsAny<RegistryCaller>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RegistryAnswer.Failed((RegistryAnswerKind)kind, RegistryErrorCodes.InvalidRegistration, "No removal."));
        var call = CreateCall();

        await CreateSut().Deregister(new RegistryDeregisterRequestV1(), call.Object);

        Assert.Equal(expected, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == RegistryErrorCodes.InvalidRegistration);
    }

    [Fact]
    public async Task Deregister_RejectsAnUnsupportedContractBeforeRemovingAnInstance()
    {
        mapper.Setup(x => x.FromWire(It.IsAny<RegistryDeregisterRequestV1>())).Returns((new RegistryContractDescriptor
        {
            Name = RegistryContractNames.Registry,
            Version = "2.0",
        }, Guid.NewGuid()));
        var call = CreateCall();

        await CreateSut().Deregister(new RegistryDeregisterRequestV1(), call.Object);

        Assert.Equal(StatusCode.InvalidArgument, call.Object.Status.StatusCode);
        control.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Deregister_MapsMalformedPayloadsToInvalidArgument()
    {
        mapper.Setup(x => x.FromWire(It.IsAny<RegistryDeregisterRequestV1>())).Throws(new FormatException("Bad identifier."));
        var call = CreateCall();

        await CreateSut().Deregister(new RegistryDeregisterRequestV1(), call.Object);

        Assert.Equal(StatusCode.InvalidArgument, call.Object.Status.StatusCode);
        control.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetRegistry_RejectsUnsupportedVersionsBeforeReadingTheAuthority()
    {
        var call = CreateCall();

        var reply = await CreateSut().GetRegistry(new RegistryReadRequest { ContractVersion = "2.0" }, call.Object);

        Assert.Null(reply.Document);
        Assert.Equal(StatusCode.FailedPrecondition, call.Object.Status.StatusCode);
        registry.VerifyNoOtherCalls();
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

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task GetRegistry_OrdinaryReadersReceivePartialStateForEitherDiagnosticKind(bool readError, bool missingService)
    {
        var document = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = "r1" },
            Diagnostics = new RegistryDiagnostics
            {
                Errors = readError ? [new RegistryError { Code = "read_failed", Source = "clinic" }] : [],
                MissingServices = missingService ? [new MissingServiceDefinition
                {
                    Service = new MissingServiceReference { Name = "expected" }, Reason = "expected",
                }] : [],
            },
        };
        authorization.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), "reader"))
            .ReturnsAsync(AuthorizationResult.Failed());
        registry.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document);
        mapper.Setup(x => x.ToWire(It.Is<RegistryDocument>(value => value.Snapshot.Partial)))
            .Returns(new RegistryDocumentV1());
        grpcCorrelation.Setup(x => x.Read(It.IsAny<Metadata>(), It.IsAny<ClaimsPrincipal>(), It.IsAny<string>(),
            It.IsAny<bool>(), It.IsAny<Guid?>())).Returns(new KaleidoCorrelationContext { RequestId = "request" });
        var call = CreateCall();

        var reply = await CreateSut(KaleidoAuthorizationMode.Authenticated).GetRegistry(new RegistryReadRequest(), call.Object);

        Assert.NotNull(reply.Document);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == KaleidoGrpcMetadataNames.RequestId
            && trailer.Value == "request");
        mapper.Verify(x => x.ToWire(It.Is<RegistryDocument>(value => value.Snapshot.Partial)), Times.Once);
        Assert.False(document.Snapshot.Partial);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("r1", false)]
    [InlineData("r1", true)]
    public async Task GetAvailability_NullChangedAndUnchangedRevisionsHaveDistinctWireShapes(string? revision, bool same)
    {
        var document = new RegistryAvailabilityDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = revision },
            AvailabilityIntervalMilliseconds = 1000,
        };
        registry.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document);
        mapper.Setup(x => x.ToWire(document)).Returns(new RegistryAvailabilityV1());

        var reply = await CreateSut().GetAvailability(new RegistryReadRequest { Revision = same ? "r1" : "other" },
            Mock.Of<ServerCallContext>());

        Assert.Equal(revision ?? string.Empty, reply.Revision);
        Assert.Equal(same, reply.NotModified);
        Assert.Equal(!same, reply.Document is not null);
        mapper.Verify(x => x.ToWire(document), same ? Times.Never : Times.Once);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("r1", false)]
    [InlineData("r1", true)]
    public async Task GetStatus_NullChangedAndUnchangedRevisionsHaveDistinctWireShapes(string? revision, bool same)
    {
        var document = new RegistryStatusDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = revision },
        };
        status.Setup(x => x.GetStatusAsync(It.IsAny<CancellationToken>())).ReturnsAsync(document);
        mapper.Setup(x => x.ToWire(document)).Returns(new RegistryStatusV1());

        var reply = await CreateSut().GetStatus(new RegistryReadRequest { Revision = same ? "r1" : "other" },
            Mock.Of<ServerCallContext>());

        Assert.Equal(revision ?? string.Empty, reply.Revision);
        Assert.Equal(same, reply.NotModified);
        Assert.Equal(!same, reply.Document is not null);
        mapper.Verify(x => x.ToWire(document), same ? Times.Never : Times.Once);
    }

    private static Mock<ServerCallContext> CreateCall(ClaimsPrincipal? principal = null)
    {
        var context = new DefaultHttpContext
        {
            User = principal ?? new ClaimsPrincipal(),
            RequestServices = Mock.Of<IServiceProvider>(),
        };
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<IDictionary<object, object>>("UserStateCore")
            .Returns(new Dictionary<object, object> { ["__HttpContext"] = context });
        call.Protected().SetupGet<Metadata>("RequestHeadersCore").Returns([]);
        call.Protected().SetupGet<Metadata>("ResponseTrailersCore").Returns([]);
        var status = new Status(StatusCode.OK, string.Empty);
        call.Protected().SetupSet<Status>("StatusCore", ItExpr.IsAny<Status>()).Callback(value => status = value);
        call.Protected().SetupGet<Status>("StatusCore").Returns(() => status);
        return call;
    }
}

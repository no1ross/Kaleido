using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Registry.Grpc;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Registry.Server;
using Kaleido.Server;
using Microsoft.AspNetCore.Authorization;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class KaleidoControlRegistryGrpcServiceTests : SutFixture
{
    private readonly Mock<IControlRegistry> control = new();
    private readonly Mock<IKaleidoRegistrySource> registry = new();
    private readonly Mock<IRegistryStatusReader> status = new();
    private readonly Mock<IRegistryV1ProtoMapper> mapper = new();

    private KaleidoControlRegistryGrpcService CreateSut() => new(control.Object, registry.Object, status.Object,
        mapper.Object, new KaleidoRegistryOptions(), new KaleidoServerOptions { AuthorizationMode = KaleidoAuthorizationMode.None },
        Mock.Of<IAuthorizationService>(), Mock.Of<IRegistryCallerAccessEvaluator>(), Mock.Of<IKaleidoGrpcCorrelation>(),
        Mock.Of<IKaleidoInboundCallerAccessor>(), Mock.Of<IKaleidoCorrelationContextInitializer>());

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
}

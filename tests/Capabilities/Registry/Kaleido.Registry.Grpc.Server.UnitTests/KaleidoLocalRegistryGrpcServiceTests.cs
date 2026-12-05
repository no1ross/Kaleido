using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry.Grpc.V1;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class KaleidoLocalRegistryGrpcServiceTests : SutFixture
{
    private readonly Mock<IKaleidoLocalRegistrySnapshot> snapshot = new();
    private readonly Mock<IRegistryV1ProtoMapper> mapper = new();

    private KaleidoLocalRegistryGrpcService CreateSut(RegistryDocument document)
    {
        snapshot.Setup(x => x.Document()).Returns(document);
        return new KaleidoLocalRegistryGrpcService(snapshot.Object, mapper.Object);
    }

    private static RegistryDocument Document() => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Snapshot = new RegistrySnapshot { GeneratedAt = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero), Revision = "r1" },
        Diagnostics = new RegistryDiagnostics(),
    };

    [Fact]
    public async Task Read_MapsTheCachedDocumentWhenNoRevisionMatches()
    {
        var document = Document();
        var wire = new RegistryDocumentV1();
        mapper.Setup(x => x.ToWire(document)).Returns(wire);

        var reply = await CreateSut(document).Read(new RegistryReadRequest { ContractVersion = RegistryContractNames.Version }, Mock.Of<ServerCallContext>());

        Assert.Same(wire, reply.Document);
        Assert.Equal("r1", reply.Revision);
        Assert.False(reply.NotModified);
        snapshot.Verify(x => x.Document(), Times.Once);
        mapper.Verify(x => x.ToWire(document), Times.Once);
    }

    [Fact]
    public async Task Read_AnUnchangedRevisionSkipsDocumentSerialization()
    {
        var reply = await CreateSut(Document()).Read(new RegistryReadRequest { Revision = "r1" }, Mock.Of<ServerCallContext>());

        Assert.True(reply.NotModified);
        Assert.Null(reply.Document);
        Assert.Equal("r1", reply.Revision);
        mapper.Verify(x => x.ToWire(It.IsAny<RegistryDocument>()), Times.Never);
    }
}

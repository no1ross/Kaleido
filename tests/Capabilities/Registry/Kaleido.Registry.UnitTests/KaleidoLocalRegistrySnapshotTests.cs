using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.UnitTests;

public sealed class KaleidoLocalRegistrySnapshotTests : Kaleido.UnitTests.SutFixture
{
    private readonly Mock<IRegistryV1DefinitionSource> definitions = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));

    private KaleidoLocalRegistrySnapshot CreateSut(ServiceDefinition service)
    {
        definitions.Setup(x => x.Service()).Returns(service);
        return new KaleidoLocalRegistrySnapshot(definitions.Object, time);
    }

    [Fact]
    public void Document_CachesOneServiceDefinitionAndRevision()
    {
        var service = new ServiceDefinition
        {
            Id = new ServiceReference { Name = "clinic", Version = "1" },
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        };
        var sut = CreateSut(service);

        var document = sut.Document();

        Assert.Same(document, sut.Document());
        Assert.Same(service, Assert.Single(document.Services));
        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version), (document.Contract.Name, document.Contract.Version));
        Assert.Equal(time.GetUtcNow(), document.Snapshot.GeneratedAt);
        Assert.NotNull(document.Snapshot.Revision);
        definitions.Verify(x => x.Service(), Times.Once);
    }
}

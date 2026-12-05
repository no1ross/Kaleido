using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.UnitTests;

public sealed class KaleidoLocalRegistryStartupTests : Kaleido.UnitTests.SutFixture
{
    private static KaleidoLocalRegistryStartup CreateSut(IRegistryV1DefinitionSource definitions) => new(definitions);

    [Fact]
    public async Task StartAsync_ResolvesTheSameValidatedLocalDefinition()
    {
        var definitions = new Mock<IRegistryV1DefinitionSource>();
        definitions.Setup(x => x.Service()).Returns(new ServiceDefinition
        {
            Id = new ServiceReference { Name = "member", Version = "1" },
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        });

        await CreateSut(definitions.Object).StartAsync(CancellationToken.None);

        definitions.Verify(x => x.Service(), Times.Once);
    }

    [Fact]
    public async Task StopAsync_DoesNotResolveTheDefinitionAgain()
    {
        var definitions = new Mock<IRegistryV1DefinitionSource>();

        await CreateSut(definitions.Object).StopAsync(CancellationToken.None);

        definitions.Verify(x => x.Service(), Times.Never);
    }
}

using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Logging;
using static Kaleido.Registry.Server.UnitTests.RegistryTestData;

namespace Kaleido.Registry.Server.UnitTests;

// The store contract (IKaleidoRegistryStoreTests), on memory: one store per test is its database.
public sealed class InMemoryKaleidoRegistryStoreTests
    : IKaleidoRegistryStoreTests
{
    private readonly InMemoryKaleidoRegistryStore store = CreateSut();

    private static InMemoryKaleidoRegistryStore CreateSut(ILogger<InMemoryKaleidoRegistryStore>? logger = null) =>
        new(logger ?? Mock.Of<ILogger<InMemoryKaleidoRegistryStore>>());

    protected override IKaleidoRegistryStore CreateStore() => store;

    // A read is a copy: later writes do not change it.
    [Fact]
    public async Task Read_ReturnsACopy()
    {
        var read = await store.ReadAsync(Cancel);
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "radiology",
            ServiceVersion = "1",
            BuildVersion = "1.0.0-preview.1",
            RegisteredUtc = Start,
        };
        var identity = new ServiceReference { Name = "radiology", Version = "1" };
        var capabilities = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = "kaleido-registry", Version = "1.0" },
            Snapshot = new RegistrySnapshot { GeneratedAt = Start },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition { Id = identity, Availability = new AvailabilityDefinition { Status = "notReported" } }],
            Routing = [new RouteDefinition { Service = identity }],
        };

        await store.AddRegistrationAsync(registration, capabilities, Cancel);
        await store.SaveInstanceAsync(Instance(registration, Start), Cancel);
        await store.GetOrSetCurrentVersionAsync("radiology", "1", Cancel);

        Assert.Empty(read.Registrations);
        Assert.Empty(read.Instances);
        Assert.Empty(read.CurrentVersions);
    }

    [Fact]
    public void Created_WarnsThatNothingSurvivesARestart()
    {
        var logger = new Mock<ILogger<InMemoryKaleidoRegistryStore>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        _ = CreateSut(logger.Object);

        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Invocations, x => x.Method.Name == nameof(ILogger.Log)).Arguments[0]);
    }
}

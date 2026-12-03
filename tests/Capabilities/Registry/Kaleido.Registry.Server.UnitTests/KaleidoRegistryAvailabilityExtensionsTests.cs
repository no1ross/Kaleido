using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Server.UnitTests;

public sealed class KaleidoRegistryAvailabilityExtensionsTests : SutFixture
{
    private static readonly RegistryDocument Registry = new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Snapshot = new RegistrySnapshot { GeneratedAt = RegistryTestData.Start },
        Diagnostics = new RegistryDiagnostics(),
        Services =
        [
            Service("radiology", "1"),
            Service("radiology", "2"),
            Service("member", "1"),
        ],
    };

    private static ServiceDefinition Service(string name, string version) => new()
    {
        Id = new ServiceReference { Name = name, Version = version },
        Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        Processes = [RegistryTestData.ProcessorWith(name, "inspect")],
        Queryables = [RegistryTestData.SourceWith(name, "Source")],
    };

    private static RegistryServiceAvailability Status(string service, string version, string status) => new()
    {
        Service = new ServiceReference { Name = service, Version = version },
        Availability = new AvailabilityDefinition { Status = status },
    };

    private static RegistryAvailabilityDocument Availability(params RegistryServiceAvailability[] services) => new()
    {
        Contract = Registry.Contract,
        Snapshot = new RegistrySnapshot { GeneratedAt = RegistryTestData.Start.AddMinutes(1) },
        AvailabilityIntervalMilliseconds = 1000,
        Services = services,
    };

    [Fact]
    public void WithAvailability_StampsEachCapability_WithItsVersionsStatus()
    {
        var registry = Registry.WithAvailability(Availability(
            Status("Radiology", "1", RegistryAvailabilityNames.Degraded),
            Status("radiology", "2", RegistryAvailabilityNames.Available),
            Status("member", "1", RegistryAvailabilityNames.Unknown)));
        Assert.Equal([RegistryAvailabilityNames.Degraded, RegistryAvailabilityNames.Available, RegistryAvailabilityNames.Unknown], registry.Services.Select(x => x.Availability.Status));
        Assert.Equal(RegistryTestData.Start.AddMinutes(1), registry.Snapshot.GeneratedAt);
        Assert.Same(Registry.Services[0].Processes, registry.Services[0].Processes);
    }

    [Fact]
    public void WithAvailability_AVersionNotListed_IsUnavailable()
    {
        var registry = Registry.WithAvailability(Availability(Status("radiology", "1", RegistryAvailabilityNames.Available)));
        Assert.Equal(RegistryAvailabilityNames.Unavailable, registry.Services[1].Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, registry.Services[2].Availability.Status);
    }

    [Fact]
    public void WithAvailability_WithoutAnyStatus_LeavesTheCapabilitiesAsTheyAre()
    {
        var registry = Registry.WithAvailability(Availability());
        Assert.Same(Registry.Services, registry.Services);
        Assert.All(registry.Services, x => Assert.Equal(RegistryAvailabilityNames.NotReported, x.Availability.Status));
        Assert.Equal(RegistryTestData.Start.AddMinutes(1), registry.Snapshot.GeneratedAt);
    }

    [Fact]
    public void WithAvailability_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => ((RegistryDocument)null!).WithAvailability(Availability()));
        Assert.Throws<ArgumentNullException>(() => Registry.WithAvailability(null!));
    }
}

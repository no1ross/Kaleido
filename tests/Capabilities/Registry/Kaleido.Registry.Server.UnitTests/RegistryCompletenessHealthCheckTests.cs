using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Server.UnitTests;

public sealed class RegistryCompletenessHealthCheckTests : SutFixture
{
    private readonly Mock<IKaleidoRegistrySource> registrations = new();
    private readonly Mock<IRegistryStatusReader> statuses = new();

    private RegistryCompletenessHealthCheck CreateSut() => new(registrations.Object, statuses.Object);

    private static readonly RegistryContractDescriptor Contract = new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static RegistrySnapshot Snapshot => new() { GeneratedAt = RegistryTestData.Start };

    private static RegistryServiceStatus Status(string version, string status, int unknown = 0) => new()
    {
        Service = new ServiceReference { Name = "radiology", Version = version },
        Availability = new AvailabilityDefinition { Status = status },
        UnknownInstances = unknown,
    };

    private void View(RegistryServiceStatus[] services, MissingServiceDefinition[] missing)
    {
        registrations.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryDocument
        {
            Contract = Contract,
            Snapshot = Snapshot,
            Diagnostics = new RegistryDiagnostics { MissingServices = missing },
        });
        statuses.Setup(x => x.GetStatusAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryStatusDocument { Contract = Contract, Snapshot = Snapshot, Services = services });
    }

    private Task<HealthCheckResult> CheckAsync() => CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(RegistryAvailabilityNames.Available)]
    [InlineData(RegistryAvailabilityNames.Degraded)]
    public async Task EverythingRegisteredAndServing_IsHealthy(string status)
    {
        View([Status("1", status)], []);
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync()).Status);
    }

    [Fact]
    public async Task SomethingMissingOrUnavailable_IsDegraded_NamingIt()
    {
        View([Status("1", RegistryAvailabilityNames.Unavailable), Status("2", RegistryAvailabilityNames.Available)],
        [
            new MissingServiceDefinition { Service = new MissingServiceReference { Name = "member" }, Reason = "lookup" },
            new MissingServiceDefinition { Service = new MissingServiceReference { Name = "clinic", Version = "3" }, Reason = "expected" },
        ]);
        var result = await CheckAsync();
        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("Missing: member, clinic/3; no ready instance: radiology/1; waiting for 0 instance(s) to report since the registry resumed (unknown: none).", result.Description);
        Assert.Equal(["radiology/1"], (IEnumerable<string>)result.Data["unavailable"]);
    }

    [Fact]
    public async Task OnlyAnUnavailableVersion_IsDegraded()
    {
        View([Status("1", RegistryAvailabilityNames.Unavailable)], []);
        var result = await CheckAsync();
        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.StartsWith("Missing: none;", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstancesNotYetHeardFrom_AreDegraded_NamingTheUnknownVersions()
    {
        View([Status("1", RegistryAvailabilityNames.Unknown, unknown: 2), Status("2", RegistryAvailabilityNames.Degraded, unknown: 1)], []);
        var result = await CheckAsync();
        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.EndsWith("waiting for 3 instance(s) to report since the registry resumed (unknown: radiology/1).", result.Description, StringComparison.Ordinal);
        Assert.Equal(3, result.Data["unconfirmedInstances"]);
    }
}

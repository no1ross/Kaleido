using Kaleido.Contracts.Registry.V1;
using Kaleido.Transport.Client.Resilience;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class RegistryDependencyHealthCheckTests : Kaleido.UnitTests.SutFixture
{
    private readonly Mock<ICentralRegistrySource> registry = new();
    private readonly KaleidoDependencyState calls = new();

    private RegistryDependencyHealthCheck CreateSut(KaleidoClientOptions? options = null, KaleidoLocalRegistryCacheState? cache = null) =>
        new(options ?? new KaleidoClientOptions { BaseUrl = "https://secret.example/" }, calls, registry.Object, cache);

    [Theory]
    [InlineData(RegistryAvailabilityNames.Available, HealthStatus.Healthy)]
    [InlineData(RegistryAvailabilityNames.Degraded, HealthStatus.Degraded)]
    [InlineData(RegistryAvailabilityNames.Unknown, HealthStatus.Degraded)]
    [InlineData(RegistryAvailabilityNames.Unavailable, HealthStatus.Unhealthy)]
    public async Task Central_UsesHeldOverallStatusWithoutNetwork(string status, HealthStatus expected)
    {
        var reference = new ServiceReference { Name = "secret-service", Version = "1" };
        registry.SetupGet(x => x.HasRead).Returns(true);
        registry.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryAvailabilityDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow },
            AvailabilityIntervalMilliseconds = 1000,
            Services = [new RegistryServiceAvailability { Service = reference, Availability = new AvailabilityDefinition { Status = status } }],
        });
        registry.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition { Id = reference, Availability = new AvailabilityDefinition { Status = status } }],
        });

        var result = await CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Status);
        Assert.DoesNotContain("secret", result.Description, StringComparison.Ordinal);
        registry.Verify(x => x.RefreshAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OneUnavailableService_MakesOverallCentralDependencyUnhealthy()
    {
        var available = new ServiceReference { Name = "orders", Version = "1" };
        var unavailable = new ServiceReference { Name = "member", Version = "2" };
        registry.SetupGet(x => x.HasRead).Returns(true);
        registry.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryAvailabilityDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow },
            AvailabilityIntervalMilliseconds = 1000,
            Services =
            [
                new RegistryServiceAvailability { Service = available, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.Available } },
                new RegistryServiceAvailability { Service = unavailable, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.Unavailable } },
            ],
        });
        registry.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UtcNow },
            Diagnostics = new RegistryDiagnostics(),
            Services =
            [
                new ServiceDefinition { Id = available, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.Available } },
                new ServiceDefinition { Id = unavailable, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.Unavailable } },
            ],
        });

        var result = await CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.DoesNotContain("member", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeldViewRefreshFailure_IsDegradedWithoutExposingItsDiagnostics()
    {
        registry.SetupGet(x => x.HasRead).Returns(true);
        registry.Setup(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryAvailabilityDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.MinValue },
            AvailabilityIntervalMilliseconds = 1000,
            Services = [new RegistryServiceAvailability
            {
                Service = new ServiceReference { Name = "member", Version = "1" },
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.Available },
            }],
        });
        registry.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.MinValue, Partial = true },
            Diagnostics = new RegistryDiagnostics { Errors = [new RegistryError { Code = "secret", Source = "secret", Message = "secret" }] },
        });
        var result = await CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.DoesNotContain("secret", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Direct_UsesOnlyStartupVerifiedCacheAndFinalCalls()
    {
        var cache = new KaleidoLocalRegistryCacheState();
        var origin = new Uri("https://secret.test/");
        var target = new KaleidoDirectTargetOptions { ServiceName = "member", ServiceVersion = "1", BaseUrl = origin.AbsoluteUri };
        var options = new KaleidoClientOptions { Targets = [target], Resilience = new() { Enabled = false } };
        var check = CreateSut(options, cache);
        var key = "/member/1|https://secret.test/";
        var entry = cache.Entries.GetOrAdd(key, static _ => new KaleidoLocalRegistryCacheEntry());
        var context = new HealthCheckContext();
        var unknown = await check.CheckHealthAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Degraded, unknown.Status);
        entry.Value = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.MinValue },
            Diagnostics = new RegistryDiagnostics(),
        };
        Assert.Equal(HealthStatus.Degraded, (await check.CheckHealthAsync(context, TestContext.Current.CancellationToken)).Status);
        calls.Observe(origin, HttpStatusCode.OK);
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(context, TestContext.Current.CancellationToken)).Status);
        calls.Failed(origin);
        var unavailable = await check.CheckHealthAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Unhealthy, unavailable.Status);
        Assert.DoesNotContain("secret", unavailable.Description, StringComparison.Ordinal);
        registry.Verify(x => x.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CentralGatewayCircuitFailure_IsUnhealthyWithoutAProbe()
    {
        calls.Failed(new Uri("https://secret.example/"));

        var result = await CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.DoesNotContain("secret", result.Description, StringComparison.Ordinal);
        registry.Verify(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BeforeFirstRead_ReportsUnknownWithoutFetching()
    {
        var result = await CreateSut().CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Degraded, result.Status);
        registry.Verify(x => x.GetAvailabilityAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}

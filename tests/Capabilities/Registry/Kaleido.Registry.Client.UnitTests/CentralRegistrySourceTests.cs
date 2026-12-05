using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class CentralRegistrySourceTests : Kaleido.UnitTests.SutFixture, IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan AvailabilityEvery = TimeSpan.FromSeconds(10);
    private static readonly RegistryContractDescriptor Contract = new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static readonly ServiceReference CodeSets = new() { Name = "code-sets", Version = "3" };
    private static readonly RegistryDocument Capabilities = new()
    {
        Contract = Contract,
        Snapshot = new RegistrySnapshot { GeneratedAt = Start, Revision = "caps-1" },
        Diagnostics = new RegistryDiagnostics(),
        Services = [new ServiceDefinition { Id = CodeSets, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported } }],
    };
    private static readonly RegistryAvailabilityDocument Available = Availability(RegistryAvailabilityNames.Available, "avail-1");

    private readonly FakeTimeProvider time = new(Start);
    private readonly Mock<IKaleidoRegistryClient> client = new();
    private readonly List<(string Document, string? ETag)> requests = [];
    private readonly Dictionary<string, Func<string?, object>> answers = new(StringComparer.Ordinal);
    private readonly List<CentralRegistrySource> created = [];

    public CentralRegistrySourceTests()
    {
        answers["capabilities"] = _ => Ok(Capabilities, "caps-1");
        answers["availability"] = _ => Ok(Available, "avail-1");
        client.Setup(x => x.GetCapabilitiesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((string? etag, CancellationToken _) => AnswerAsync<RegistryDocument>("capabilities", etag));
        client.Setup(x => x.GetAvailabilityAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((string? etag, CancellationToken _) => AnswerAsync<RegistryAvailabilityDocument>("availability", etag));
    }

    private Task<KaleidoRegistryDocument<T>> AnswerAsync<T>(string document, string? etag) where T : class
    {
        requests.Add((document, etag));
        var result = answers[document](etag);
        return result is Exception exception
            ? Task.FromException<KaleidoRegistryDocument<T>>(exception)
            : Task.FromResult((KaleidoRegistryDocument<T>)result);
    }

    private CentralRegistrySource CreateSut(ILogger<CentralRegistrySource>? logger = null)
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(x => x.GetService(typeof(IKaleidoRegistryClient))).Returns(client.Object);
        var scope = new Mock<IServiceScope>();
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(x => x.CreateScope()).Returns(scope.Object);
        var sut = new CentralRegistrySource(factory.Object, time, logger ?? NullLogger<CentralRegistrySource>.Instance);
        created.Add(sut);
        return sut;
    }

    public void Dispose()
    {
        foreach (var sut in created)
        {
            sut.Dispose();
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static RegistryAvailabilityDocument Availability(string status, string revision) => new()
    {
        Contract = Contract,
        Services = [new RegistryServiceAvailability
        {
            Service = CodeSets,
            IsCurrent = true,
            Availability = new AvailabilityDefinition { Status = status },
        }],
        AvailabilityIntervalMilliseconds = (long)AvailabilityEvery.TotalMilliseconds,
        CapabilitiesRevision = "caps-1",
        Snapshot = new RegistrySnapshot { GeneratedAt = Start, Revision = revision },
    };

    private static KaleidoRegistryDocument<T> Ok<T>(T value, string etag) where T : class =>
        new(value, $"\"{etag}\"", NotModified: false);

    private static KaleidoRegistryDocument<T> Unchanged<T>() where T : class =>
        new(null, null, NotModified: true);

    private static KaleidoRegistryClientException Failed(string? status) =>
        new(RegistryClientErrorCodes.RequestFailed, "The registry could not be read.", status);

    private int Reads(string document) => requests.Count(x => x.Document == document);

    [Fact]
    public async Task BeforeTheFirstRead_TheRegistryIsEmpty_AndPartial()
    {
        var sut = CreateSut();
        var registry = await sut.GetAsync(Cancel);

        Assert.Empty(registry.Services);
        Assert.True(registry.Snapshot.Partial);
        Assert.Equal(RegistryClientErrorCodes.RequestFailed, Assert.Single(registry.Diagnostics.Errors).Code);
        Assert.Equal(CentralRegistrySource.ErrorSource, Assert.Single(registry.Diagnostics.Errors).Source);
        Assert.Null(registry.Snapshot.Revision);
        Assert.False(sut.HasRead);
    }

    [Fact]
    public async Task AfterASync_TheRegistry_IsTheCapabilitiesWithTheirStatus()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);

        var registry = await sut.GetAsync(Cancel);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(registry.Services).Availability.Status);
        Assert.Empty(registry.Diagnostics.Errors);
        Assert.Equal("avail-1", registry.Snapshot.Revision);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single((await sut.GetAvailabilityAsync(Cancel)).Services).Availability.Status);
        Assert.True(sut.HasRead);
        client.Verify(x => x.GetCapabilitiesAsync(null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CurrentCapabilities_AreNotReadAgain()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        for (var i = 0; i < 10; i++)
        {
            time.Advance(AvailabilityEvery);
            await sut.SyncAsync(force: false, Cancel);
        }

        Assert.Equal((1, 11), (Reads("capabilities"), Reads("availability")));
    }

    [Fact]
    public async Task NewCapabilities_AreReadInTheSameCheck()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        var deployed = Capabilities with
        {
            Services = [.. Capabilities.Services, new ServiceDefinition
            {
                Id = new ServiceReference { Name = "member", Version = "1" },
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            }],
            Snapshot = Capabilities.Snapshot with { Revision = "caps-2" },
        };
        answers["capabilities"] = _ => Ok(deployed, "caps-2");
        answers["availability"] = _ => Ok(Available with { CapabilitiesRevision = "caps-2", Snapshot = Available.Snapshot with { Revision = "avail-2" } }, "avail-2");

        time.Advance(AvailabilityEvery);
        await sut.SyncAsync(force: false, Cancel);

        Assert.Equal(2, Reads("capabilities"));
        Assert.Equal(["code-sets", "member"], (await sut.GetAsync(Cancel)).Services.Select(x => x.Id.Name).Order());
    }

    [Fact]
    public async Task WithoutACapabilitiesRevision_TheCapabilitiesAreCheckedEachTime()
    {
        answers["availability"] = _ => Ok(Available with { CapabilitiesRevision = null }, "avail-1");
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        answers["capabilities"] = _ => Unchanged<RegistryDocument>();

        time.Advance(AvailabilityEvery);
        await sut.SyncAsync(force: false, Cancel);

        Assert.Equal(2, Reads("capabilities"));
        Assert.Equal("\"caps-1\"", requests.Last(x => x.Document == "capabilities").ETag);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 2)]
    public async Task TheAvailability_IsCheckedOnItsInterval(long ticksFromTheInterval, int reads)
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        time.Advance(AvailabilityEvery + TimeSpan.FromTicks(ticksFromTheInterval));
        answers["availability"] = _ => Unchanged<RegistryAvailabilityDocument>();
        await sut.SyncAsync(force: false, Cancel);

        Assert.Equal(reads, Reads("availability"));
    }

    [Fact]
    public async Task ANotModifiedAnswer_KeepsTheRegistry()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        var first = await sut.GetAsync(Cancel);
        answers["capabilities"] = _ => Unchanged<RegistryDocument>();
        answers["availability"] = _ => Unchanged<RegistryAvailabilityDocument>();
        await sut.SyncAsync(force: true, Cancel);

        Assert.Equal(first.Snapshot.Revision, (await sut.GetAsync(Cancel)).Snapshot.Revision);
        Assert.Equal("\"caps-1\"", requests.Last(x => x.Document == "capabilities").ETag);
    }

    [Fact]
    public async Task ANotModifiedAnswerBeforeTheFirstRead_IsAPartialFailure()
    {
        answers["availability"] = _ => Unchanged<RegistryAvailabilityDocument>();
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);

        Assert.False(sut.HasRead);
        Assert.Contains("availability unchanged before it was read", Assert.Single((await sut.GetAsync(Cancel)).Diagnostics.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewAnswerWithoutPayload_KeepsTheLastGoodRegistryWithAFailure()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        answers["availability"] = _ => new KaleidoRegistryDocument<RegistryAvailabilityDocument>(null, null, NotModified: false);
        await sut.SyncAsync(force: true, Cancel);

        var registry = await sut.GetAsync(Cancel);
        Assert.Single(registry.Services);
        Assert.True(registry.Snapshot.Partial);
        Assert.Null(registry.Snapshot.Revision);
        Assert.Contains("availability with no payload", Assert.Single(registry.Diagnostics.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStatusFlip_IsANewRegistry()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        var first = await sut.GetAsync(Cancel);
        answers["availability"] = _ => Ok(Availability(RegistryAvailabilityNames.Unavailable, "avail-2"), "avail-2");
        time.Advance(AvailabilityEvery);
        await sut.SyncAsync(force: false, Cancel);

        var flipped = await sut.GetAsync(Cancel);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, Assert.Single(flipped.Services).Availability.Status);
        Assert.NotEqual(first.Snapshot.Revision, flipped.Snapshot.Revision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedRead_KeepsTheLastCopy_PartialUntilItRecovers(bool unreachable)
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        answers["availability"] = _ => unreachable ? Failed(null) : Failed("503");
        await sut.SyncAsync(force: true, Cancel);
        var failed = await sut.GetAsync(Cancel);
        answers["availability"] = _ => Ok(Available, "avail-1");
        await sut.SyncAsync(force: true, Cancel);
        var recovered = await sut.GetAsync(Cancel);

        Assert.Single(failed.Services);
        Assert.True(failed.Snapshot.Partial);
        Assert.Equal(CentralRegistrySource.ErrorSource, Assert.Single(failed.Diagnostics.Errors).Source);
        Assert.Null(failed.Snapshot.Revision);
        Assert.Empty(recovered.Diagnostics.Errors);
        Assert.NotNull(recovered.Snapshot.Revision);
    }

    [Theory]
    [InlineData("503")]
    [InlineData(null)]
    public async Task AFailedAvailabilityRead_LogsItsStatusOrTransportFailure(string? status)
    {
        answers["availability"] = _ => Failed(status);
        var logger = new Mock<ILogger<CentralRegistrySource>>();
        logger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true);
        var sut = CreateSut(logger.Object);
        await sut.SyncAsync(force: true, Cancel);

        var log = Assert.Single(logger.Invocations, x => x.Method.Name == nameof(ILogger.Log));
        Assert.Equal(LogLevel.Warning, log.Arguments[0]);
        var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(log.Arguments[2]);
        Assert.Contains(fields, field => field.Key == "{OriginalFormat}");
        Assert.Contains(status ?? "availability", log.Arguments[2].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_ReadsBothNow()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        await sut.RefreshAsync(Cancel);
        Assert.Equal((2, 2), (Reads("capabilities"), Reads("availability")));
    }

    [Fact]
    public async Task WhenTheFirstReadFails_TheRegistryStaysEmpty_WithTheReason()
    {
        answers["capabilities"] = _ => Failed("403");
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);

        var registry = await sut.GetAsync(Cancel);
        Assert.Empty(registry.Services);
        Assert.Contains("403", Assert.Single(registry.Diagnostics.Errors).Message, StringComparison.Ordinal);
        Assert.False(sut.HasRead);
    }

    [Fact]
    public async Task TheNextCheck_FollowsTheRegistrysInterval()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        Assert.Equal(AvailabilityEvery, sut.NextCheck);
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(AvailabilityEvery - TimeSpan.FromSeconds(4), sut.NextCheck);
        answers["availability"] = _ => Ok(Available with
        {
            AvailabilityIntervalMilliseconds = (long)TimeSpan.FromMinutes(5).TotalMilliseconds,
            Snapshot = Available.Snapshot with { Revision = "avail-slow" },
        }, "avail-slow");
        await sut.SyncAsync(force: true, Cancel);
        Assert.Equal(TimeSpan.FromMinutes(5), sut.NextCheck);
    }

    [Fact]
    public async Task AnOverdueAvailabilityCheck_IsDueImmediately()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        time.Advance(AvailabilityEvery + TimeSpan.FromTicks(1));
        Assert.Equal(TimeSpan.Zero, sut.NextCheck);
    }

    [Fact]
    public async Task WithoutTheRegistrysPace_TheNextCheck_IsTheRetry()
    {
        answers["availability"] = _ => Failed("503");
        var sut = CreateSut();
        Assert.Equal(RegistryRetry.First, sut.NextCheck);
        await sut.SyncAsync(force: true, Cancel);
        Assert.Equal(RegistryRetry.First, sut.NextCheck);
        await sut.SyncAsync(force: false, Cancel);
        Assert.Equal(RegistryRetry.After(1), sut.NextCheck);
        answers["availability"] = _ => Ok(Available, "avail-1");
        await sut.SyncAsync(force: false, Cancel);
        Assert.Equal(AvailabilityEvery, sut.NextCheck);
    }

    [Fact]
    public async Task ARegistryNamingNoInterval_IsRejectedAndRetried()
    {
        answers["availability"] = _ => Ok(Available with { AvailabilityIntervalMilliseconds = 0 }, "avail-1");
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        await sut.SyncAsync(force: false, Cancel);
        Assert.False(sut.HasRead);
        Assert.Equal(RegistryRetry.After(1), sut.NextCheck);
        Assert.Equal(RegistryClientErrorCodes.RequestFailed, Assert.Single((await sut.GetAsync(Cancel)).Diagnostics.Errors).Code);
        Assert.Equal(2, Reads("availability"));
    }

    [Fact]
    public async Task AfterAGoodRead_AFailedRead_BacksOff()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        answers["availability"] = _ => Failed("503");
        await sut.SyncAsync(force: true, Cancel);
        Assert.Equal(RegistryRetry.First, sut.NextCheck);
        await sut.SyncAsync(force: true, Cancel);
        Assert.Equal(RegistryRetry.After(1), sut.NextCheck);
    }

    [Fact]
    public async Task ComposedRegistry_PreservesCapabilityMetadataRoutesAndDiagnostics()
    {
        var missing = new MissingServiceDefinition
        {
            Service = new MissingServiceReference { Name = "absent" },
            Reason = "expected",
        };
        var route = new RouteDefinition { Service = CodeSets };
        var process = new ProcessDefinition { Id = "lookup" };
        var queryable = new QueryableDefinition { Id = "search" };
        answers["capabilities"] = _ => Ok(Capabilities with
        {
            Services = [Capabilities.Services[0] with { Processes = [process], Queryables = [queryable] }],
            Routing = [route],
            Diagnostics = new RegistryDiagnostics { MissingServices = [missing] },
            Snapshot = Capabilities.Snapshot with { Partial = true },
        }, "caps-1");
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);

        var registry = await sut.GetAsync(Cancel);
        Assert.Same(process, Assert.Single(Assert.Single(registry.Services).Processes));
        Assert.Same(queryable, Assert.Single(Assert.Single(registry.Services).Queryables));
        Assert.Same(route, Assert.Single(registry.Routing));
        Assert.Same(missing, Assert.Single(registry.Diagnostics.MissingServices));
        Assert.True(registry.Snapshot.Partial);
    }

    [Fact]
    public async Task UnknownContract_FailsClosedAndKeepsLastGoodCopy()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        answers["availability"] = _ => Ok(Available with
        {
            Contract = Contract with { Version = "2.0" },
            Snapshot = Available.Snapshot with { Revision = "unknown" },
        }, "unknown");
        await sut.SyncAsync(force: true, Cancel);

        var registry = await sut.GetAsync(Cancel);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(registry.Services).Availability.Status);
        Assert.True(registry.Snapshot.Partial);
        Assert.Null(registry.Snapshot.Revision);
        Assert.Equal(RegistryClientErrorCodes.RequestFailed, Assert.Single(registry.Diagnostics.Errors).Code);
        Assert.Equal("avail-1", (await sut.GetAvailabilityAsync(Cancel)).Snapshot.Revision);
    }

    [Fact]
    public async Task UnknownCapabilitiesContract_DoesNotReplaceHeldDefinitions()
    {
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        answers["capabilities"] = _ => Ok(Capabilities with
        {
            Contract = Contract with { Name = "other-registry" },
            Services = [],
        }, "invalid");
        await sut.SyncAsync(force: true, Cancel);

        var registry = await sut.GetAsync(Cancel);
        Assert.Single(registry.Services);
        Assert.True(registry.Snapshot.Partial);
        Assert.Equal(RegistryClientErrorCodes.RequestFailed, Assert.Single(registry.Diagnostics.Errors).Code);
        Assert.Equal("\"caps-1\"", requests.Last(x => x.Document == "capabilities").ETag);
    }

    [Fact]
    public async Task Availability_IsMatchedByServiceNameAndExactVersion()
    {
        var otherVersion = new ServiceReference { Name = "CODE-SETS", Version = "4" };
        answers["capabilities"] = _ => Ok(Capabilities with
        {
            Services = [.. Capabilities.Services, Capabilities.Services[0] with { Id = otherVersion }],
        }, "caps-1");
        answers["availability"] = _ => Ok(Available with
        {
            Services = [.. Available.Services, new RegistryServiceAvailability
            {
                Service = otherVersion,
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.Degraded },
            }],
        }, "avail-1");
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);

        var services = (await sut.GetAsync(Cancel)).Services;
        Assert.Equal(RegistryAvailabilityNames.Available, services[0].Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Degraded, services[1].Availability.Status);
    }

    [Fact]
    public async Task TransportExceptionMessage_IsNotPublishedInDiagnostics()
    {
        answers["availability"] = _ => new KaleidoRegistryClientException(RegistryClientErrorCodes.RequestFailed, "secret-token");
        var sut = CreateSut();
        await sut.SyncAsync(force: true, Cancel);
        Assert.DoesNotContain("secret-token", Assert.Single((await sut.GetAsync(Cancel)).Diagnostics.Errors).Message, StringComparison.Ordinal);
    }
}

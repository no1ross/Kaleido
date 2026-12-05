using System.Collections.Concurrent;
using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class ControlRegistryRegistrarTests : Kaleido.UnitTests.SutFixture
{
    private static readonly DateTimeOffset Start = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid InstanceId = Guid.Parse("4b8d3c1e-2f6a-4c7b-9e0d-1a2b3c4d5e6f");
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private enum RegistryOperation { Register, Heartbeat, Deregister }
    private enum RegistryReply { Ok, Unavailable, Forbidden, Unknown }

    private readonly TimerObservingClock time = new(Start);
    private readonly Mock<IKaleidoRegistryClient> client = new();
    private readonly ConcurrentQueue<(RegistryOperation Operation, RegistryRegistration? Registration, RegistryHeartbeat? Heartbeat)> calls = new();
    private readonly Mock<ICentralRegistrySource> registry = new();
    private readonly Mock<IRegistryV1DefinitionSource> local = new();
    private static readonly RegistryContractDescriptor V1 = new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static readonly ServiceReference Service = new() { Name = "code-sets", Version = "3" };
    private static readonly BindingDefinition QueryBinding = new() { Transport = "http", Operation = "query", Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/codesetsource/query" } };
    private Func<RegistryOperation, RegistryReply> answer = _ => RegistryReply.Ok;
    private TaskCompletionSource<int> reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int expected = 1;
    private long leaseIntervalMilliseconds = (long)Interval.TotalMilliseconds;
    private RegistryContractDescriptor leaseContract = V1;
    private Guid leaseInstance = InstanceId;

    public ControlRegistryRegistrarTests()
    {
        local.Setup(x => x.Service()).Returns(new ServiceDefinition
        {
            Id = Service,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Queryables = [new QueryableDefinition { Id = "CodeSetSource", Bindings = [QueryBinding] }],
        });
        client.Setup(x => x.RegisterAsync(It.IsAny<RegistryRegistration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RegistryRegistration registration, CancellationToken _) =>
            {
                var lease = Lease();
                var status = Record(RegistryOperation.Register, registration: registration);
                return status == RegistryReply.Ok ? lease : throw Failure(status);
            });
        client.Setup(x => x.HeartbeatAsync(It.IsAny<Guid>(), It.IsAny<RegistryHeartbeat>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, RegistryHeartbeat heartbeat, CancellationToken _) =>
            {
                var lease = Lease();
                var status = Record(RegistryOperation.Heartbeat, heartbeat: heartbeat);
                return status == RegistryReply.Unknown ? null : status == RegistryReply.Ok ? lease : throw Failure(status);
            });
        client.Setup(x => x.DeregisterAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                Record(RegistryOperation.Deregister);
                return Task.CompletedTask;
            });
    }

    private RegistryLease Lease() => new() { Contract = leaseContract, InstanceId = leaseInstance, HeartbeatIntervalMilliseconds = leaseIntervalMilliseconds, LeaseUntilUtc = Start };

    private static KaleidoRegistryClientException Failure(RegistryReply status) =>
        new(RegistryClientErrorCodes.RequestFailed, "The registry refused the call.", status == RegistryReply.Forbidden ? "403" : "503");

    private RegistryReply Record(RegistryOperation operation, RegistryRegistration? registration = null, RegistryHeartbeat? heartbeat = null)
    {
        calls.Enqueue((operation, registration, heartbeat));
        var status = answer(operation);
        if (calls.Count >= expected)
        {
            reached.TrySetResult(calls.Count);
        }

        return status;
    }

    private ControlRegistryRegistrar CreateSut(
        HealthCheckService? health = null,
        double jitter = 0,
        IRegistryV1DefinitionSource? definitions = null,
        IReadOnlyCollection<TransportRouteDefinition>? transports = null,
        ILogger<ControlRegistryRegistrar>? logger = null)
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(x => x.GetService(typeof(IKaleidoRegistryClient))).Returns(client.Object);
        var scope = new Mock<IServiceScope>();
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(x => x.CreateScope()).Returns(scope.Object);

        return new ControlRegistryRegistrar(
            factory.Object,
            new KaleidoServiceOptions { ServiceName = "code-sets", ServiceVersion = "3", InstanceId = InstanceId },
            definitions ?? local.Object,
            transports ?? [], registry.Object, health is null ? [] : [health], time,
            logger ?? NullLogger<ControlRegistryRegistrar>.Instance)
        {
            Jitter = () => jitter,
        };
    }

    private static Mock<ILogger<ControlRegistryRegistrar>> EnabledLogger()
    {
        var logger = new Mock<ILogger<ControlRegistryRegistrar>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        return logger;
    }

    private static void AssertLogged(Mock<ILogger<ControlRegistryRegistrar>> logger, LogLevel level, string fragment)
    {
        var log = logger.Invocations.First(x => x.Method.Name == nameof(ILogger.Log) &&
            (LogLevel)x.Arguments[0] == level &&
            x.Arguments[2].ToString()!.Contains(fragment, StringComparison.Ordinal));
        var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(log.Arguments[2]);
        Assert.Contains(fields, field => field.Key == "{OriginalFormat}");
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task CalledAsync(int count)
    {
        expected = count;
        reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (calls.Count < count)
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        }
    }

    private (RegistryOperation Operation, RegistryRegistration? Registration, RegistryHeartbeat? Heartbeat)[] Calls => [.. calls];

    [Fact]
    public async Task ConsumerOnlyHost_NeverRegistersAnEmptyPublication()
    {
        var source = new Mock<IRegistryV1DefinitionSource>();
        source.Setup(x => x.Service()).Returns(new ServiceDefinition { Id = Service, Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported } });
        var sut = CreateSut(definitions: source.Object);

        await sut.StartAsync(Cancel);
        await sut.StopAsync(Cancel);

        Assert.False(sut.Publishes);
        Assert.False(sut.HasRegistered);
        client.Verify(x => x.RegisterAsync(It.IsAny<RegistryRegistration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ALocalCatalogWithoutAnInstalledTransport_DoesNotPublish()
    {
        var definitions = new Mock<IRegistryV1DefinitionSource>();
        definitions.Setup(x => x.Service()).Returns(new ServiceDefinition
        {
            Id = Service,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Queryables = [new QueryableDefinition { Id = "CodeSetSource" }],
        });
        var sut = CreateSut(definitions: definitions.Object);

        await sut.StartAsync(Cancel);
        await sut.StopAsync(Cancel);

        Assert.False(sut.Publishes);
        client.Verify(x => x.RegisterAsync(It.IsAny<RegistryRegistration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InstalledTransportContributesOnlyItsOwnBindingsToTheCatalog()
    {
        var definitions = new Mock<IRegistryV1DefinitionSource>();
        var published = new ServiceDefinition
        {
            Id = Service,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Queryables = [new QueryableDefinition { Id = "CodeSetSource", Bindings = [QueryBinding] }],
        };
        definitions.Setup(x => x.Service()).Returns(published);
        var sut = CreateSut(definitions: definitions.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        Assert.True(sut.Publishes);
        var item = Assert.Single(Assert.IsType<RegistryRegistration>(Calls[0].Registration).Queryables);
        Assert.Same(published.Queryables[0], item);
        Assert.Equal("CodeSetSource", item.Id);
        Assert.Equal("/queryable/codesetsource/query", Assert.Single(item.Bindings).Http?.Path);
        definitions.Verify(x => x.Service(), Times.Once);
    }

    [Fact]
    public async Task OnlyStepAndViewBindings_StillPublishTheEffectiveDefinitions()
    {
        var step = new StepDefinition
        {
            Id = "start",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
            Bindings = [new BindingDefinition { Transport = "http", Operation = "execute", Http = new HttpBindingDefinition { Method = "POST", Path = "/process/start" } }],
        };
        var view = new QueryableViewDefinition
        {
            Id = "recent",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
            Bindings = [QueryBinding],
        };
        var source = new Mock<IRegistryV1DefinitionSource>();
        source.Setup(x => x.Service()).Returns(new ServiceDefinition
        {
            Id = Service,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Processes = [new ProcessDefinition { Id = "codes", Steps = [step] }],
            Queryables = [new QueryableDefinition { Id = "CodeSetSource", Views = [view] }],
        });
        var sut = CreateSut(definitions: source.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        Assert.True(sut.Publishes);
        var registration = Assert.IsType<RegistryRegistration>(Calls[0].Registration);
        Assert.Same(step, Assert.Single(Assert.Single(registration.Processes).Steps));
        Assert.Same(view, Assert.Single(Assert.Single(registration.Queryables).Views));
    }

    [Fact]
    public async Task AtStartup_ItRegistersItsOwnCapabilities_ThenReadsTheRegistry()
    {
        var sut = CreateSut();

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        var (operation, registration, _) = Calls[0];
        Assert.Equal(RegistryOperation.Register, operation);
        Assert.Equal(V1, registration?.Contract);
        Assert.Equal(Service, registration?.Service);
        Assert.Equal(InstanceId, registration?.InstanceId);
        Assert.Equal(ControlRegistryRegistrar.ReadBuildVersion(Assembly.GetEntryAssembly()), registration?.BuildVersion);
        Assert.DoesNotContain('+', registration!.BuildVersion);
        Assert.Same(local.Object.Service().Queryables[0], Assert.Single(registration.Queryables));
        Assert.Empty(registration.Routing);
        Assert.True(sut.HasRegistered);
        registry.Verify(x => x.RefreshAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AtStartup_PublishesTheCachedEffectiveDefinitionsAndOptionalLogicalRoutes()
    {
        var process = new ProcessDefinition { Id = "code-sets", Bindings = [new BindingDefinition { Transport = "http", Operation = "execute", Http = new HttpBindingDefinition { Method = "POST", Path = "/process/code-sets" } }] };
        var published = new ServiceDefinition
        {
            Id = Service,
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Processes = [process],
            Queryables = [new QueryableDefinition { Id = "CodeSetSource", Bindings = [QueryBinding] }],
        };
        var definitions = new Mock<IRegistryV1DefinitionSource>();
        definitions.Setup(x => x.Service()).Returns(published);
        var route = new TransportRouteDefinition { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/" } };
        var sut = CreateSut(definitions: definitions.Object, transports: [route]);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        var registration = Assert.IsType<RegistryRegistration>(Calls[0].Registration);
        Assert.Same(process, Assert.Single(registration.Processes));
        Assert.Same(published.Queryables[0], Assert.Single(registration.Queryables));
        var routing = Assert.Single(registration.Routing);
        Assert.Equal(Service, routing.Service);
        Assert.Same(route, Assert.Single(routing.Transports));
        definitions.Verify(x => x.Service(), Times.Once);
    }

    [Fact]
    public void BuildVersion_RequiresTheServiceProductVersion()
    {
        Assert.Equal(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0],
            ControlRegistryRegistrar.ReadBuildVersion(Assembly.GetEntryAssembly()));
        Assert.Throws<KaleidoConfigurationException>(() => ControlRegistryRegistrar.ReadBuildVersion(null));
    }

    [Fact]
    public async Task ARegistrationThatFails_IsRetried_AfterItsBackoff()
    {
        answer = _ => calls.Count == 1 ? RegistryReply.Unavailable : RegistryReply.Ok;
        var logger = EnabledLogger();
        var sut = CreateSut(logger: logger.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        Assert.False(sut.HasRegistered);
        await time.WaitForTimer(RegistryRetry.First).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(RegistryRetry.First - TimeSpan.FromTicks(1));
        Assert.Single(Calls);
        time.Advance(TimeSpan.FromTicks(1));
        await CalledAsync(2);
        await sut.StopAsync(Cancel);

        Assert.All(Calls.Take(2), x => Assert.Equal(RegistryOperation.Register, x.Operation));
        Assert.True(sut.HasRegistered);
        AssertLogged(logger, LogLevel.Warning, "503");
    }

    [Fact]
    public async Task AnUnreachableRegistry_IsReportedAndRetried()
    {
        client.Setup(x => x.RegisterAsync(It.IsAny<RegistryRegistration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RegistryRegistration registration, CancellationToken _) =>
            {
                Record(RegistryOperation.Register, registration: registration);
                return calls.Count == 1
                    ? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RequestFailed, "Registry unreachable.", status: null)
                    : Lease();
            });
        var logger = EnabledLogger();
        var sut = CreateSut(logger: logger.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        Assert.False(sut.HasRegistered);
        await time.WaitForTimer(RegistryRetry.First).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(RegistryRetry.First);
        await CalledAsync(2);
        await sut.StopAsync(Cancel);

        Assert.True(sut.HasRegistered);
        AssertLogged(logger, LogLevel.Warning, "registration");
    }

    [Fact]
    public async Task OnceRegistered_ItHeartbeatsAtTheLeasesInterval_WithItsLocalHealth()
    {
        var health = new Mock<HealthCheckService>();
        health.Setup(x => x.CheckHealthAsync(It.IsAny<Func<HealthCheckRegistration, bool>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HealthReport(new Dictionary<string, HealthReportEntry>(), HealthStatus.Unhealthy, TimeSpan.Zero));
        var sut = CreateSut(health.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(Interval - TimeSpan.FromTicks(1));
        Assert.Single(Calls);
        time.Advance(TimeSpan.FromTicks(1));
        await CalledAsync(2);
        await sut.StopAsync(Cancel);

        Assert.Equal(RegistryOperation.Heartbeat, Calls[1].Operation);
        Assert.Equal(V1, Calls[1].Heartbeat?.Contract);
        Assert.False(Calls[1].Heartbeat!.Healthy);
    }

    [Fact]
    public async Task RenewedLeaseChangesTheNextHeartbeatInterval()
    {
        var sut = CreateSut();
        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        leaseIntervalMilliseconds = 20_000;
        time.Advance(Interval);
        await CalledAsync(2);
        await time.WaitForTimer(TimeSpan.FromSeconds(20)).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(TimeSpan.FromSeconds(20) - TimeSpan.FromTicks(1));
        Assert.Equal(2, Calls.Length);
        time.Advance(TimeSpan.FromTicks(1));
        await CalledAsync(3);
        await sut.StopAsync(Cancel);

        Assert.Equal([RegistryOperation.Register, RegistryOperation.Heartbeat, RegistryOperation.Heartbeat], Calls.Take(3).Select(x => x.Operation));
    }

    [Fact]
    public async Task TheHealthReported_ComesFromLocalChecksOnly()
    {
        Func<HealthCheckRegistration, bool>? predicate = null;
        var health = new Mock<HealthCheckService>();
        health.Setup(x => x.CheckHealthAsync(It.IsAny<Func<HealthCheckRegistration, bool>?>(), It.IsAny<CancellationToken>()))
            .Callback((Func<HealthCheckRegistration, bool>? p, CancellationToken _) => predicate = p)
            .ReturnsAsync(new HealthReport(new Dictionary<string, HealthReportEntry>(), HealthStatus.Healthy, TimeSpan.Zero));
        var sut = CreateSut(health.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(Interval);
        await CalledAsync(2);
        await sut.StopAsync(Cancel);

        static HealthCheckRegistration Check(string name, params string[] tags) => new(name, Mock.Of<IHealthCheck>(), null, tags);
        Assert.NotNull(predicate);
        Assert.True(predicate(Check("kaleido-registry-store", "ready")));
        Assert.False(predicate(Check("kaleido-client-member", "remote")));
        Assert.False(predicate(Check(RegistrationHealthCheck.Name, "ready")));
        Assert.True(Calls[1].Heartbeat!.Healthy);
    }

    [Fact]
    public async Task AHeartbeatTheRegistryDoesNotKnow_RegistersAgain()
    {
        answer = operation => operation == RegistryOperation.Heartbeat ? RegistryReply.Unknown : RegistryReply.Ok;
        var logger = EnabledLogger();
        var sut = CreateSut(logger: logger.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(Interval);
        await CalledAsync(3);
        await sut.StopAsync(Cancel);

        Assert.Equal([RegistryOperation.Register, RegistryOperation.Heartbeat, RegistryOperation.Register], Calls.Take(3).Select(x => x.Operation));
        AssertLogged(logger, LogLevel.Warning, InstanceId.ToString());
    }

    [Fact]
    public async Task AHeartbeatThatFails_IsTriedAgainAtTheNextInterval_AndTheInstanceStaysReady()
    {
        answer = operation => operation == RegistryOperation.Heartbeat ? RegistryReply.Unavailable : RegistryReply.Ok;
        var logger = EnabledLogger();
        var sut = CreateSut(logger: logger.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(Interval);
        await CalledAsync(2);
        await time.WaitForTimer(Interval, ordinal: 2).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(Interval);
        await CalledAsync(3);
        await sut.StopAsync(Cancel);

        Assert.Equal([RegistryOperation.Register, RegistryOperation.Heartbeat, RegistryOperation.Heartbeat], Calls.Take(3).Select(x => x.Operation));
        Assert.True(sut.HasRegistered);
        AssertLogged(logger, LogLevel.Warning, "503");
    }

    [Fact]
    public async Task AtShutdown_ARegisteredInstance_Deregisters()
    {
        var sut = CreateSut();

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        Assert.Equal(RegistryOperation.Deregister, Calls[^1].Operation);
    }

    [Fact]
    public async Task AtShutdown_AFailedDeregistration_IsBestEffortAndLogged()
    {
        client.Setup(x => x.DeregisterAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                Record(RegistryOperation.Deregister);
                return Task.FromException(new KaleidoRegistryClientException(RegistryClientErrorCodes.RequestFailed, "Registry unreachable.", status: null));
            });
        var logger = EnabledLogger();
        var sut = CreateSut(logger: logger.Object);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        Assert.Equal(RegistryOperation.Deregister, Calls[^1].Operation);
        AssertLogged(logger, LogLevel.Warning, "deregistration");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AtShutdown_CanceledDeregistration_DoesNotFailHostShutdown(bool wrappedFailure)
    {
        var sut = CreateSut();
        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        using var shutdown = new CancellationTokenSource();
        client.Setup(x => x.DeregisterAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken token) =>
            {
                Record(RegistryOperation.Deregister);
                shutdown.Cancel();
                return wrappedFailure
                    ? Task.FromException(new KaleidoRegistryClientException(RegistryClientErrorCodes.RequestFailed, "Registry unreachable."))
                    : Task.FromCanceled(token);
            });

        await sut.StopAsync(shutdown.Token);

        Assert.Equal(RegistryOperation.Deregister, Calls[^1].Operation);
    }

    [Fact]
    public async Task AtShutdown_AnInstanceNeverRegistered_SendsNothing()
    {
        answer = _ => RegistryReply.Forbidden;
        var sut = CreateSut();

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await sut.StopAsync(Cancel);

        Assert.DoesNotContain(Calls, x => x.Operation == RegistryOperation.Deregister);
    }

    [Fact]
    public async Task TheWaits_AreSpreadByTheJitter()
    {
        var sut = CreateSut(jitter: 1);

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval * 1.1).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance((Interval * 1.1) - TimeSpan.FromTicks(1));
        Assert.Single(Calls);
        time.Advance(TimeSpan.FromTicks(1));
        await CalledAsync(2);
        await sut.StopAsync(Cancel);
    }

    [Fact]
    public async Task ARegistrationWhoseLeaseNamesNoInterval_IsRetried()
    {
        leaseIntervalMilliseconds = 0;
        var sut = CreateSut();

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        Assert.False(sut.HasRegistered);
        await time.WaitForTimer(RegistryRetry.First).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        leaseIntervalMilliseconds = 20_000;
        time.Advance(RegistryRetry.First);
        await CalledAsync(2);
        await time.WaitForTimer(TimeSpan.FromSeconds(20)).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        time.Advance(TimeSpan.FromSeconds(20) - TimeSpan.FromTicks(1));
        Assert.Equal(2, Calls.Length);
        time.Advance(TimeSpan.FromTicks(1));
        await CalledAsync(3);
        await sut.StopAsync(Cancel);

        Assert.Equal([RegistryOperation.Register, RegistryOperation.Register, RegistryOperation.Heartbeat], Calls.Take(3).Select(x => x.Operation));
    }

    [Theory]
    [InlineData("contract", 10_000L)]
    [InlineData("instance", 10_000L)]
    [InlineData("negative", -1L)]
    [InlineData("overflow", long.MaxValue)]
    public async Task ARegistrationWithAnInvalidV1Lease_IsRetried(string invalid, long milliseconds)
    {
        SetInvalidLease(invalid, milliseconds);
        var sut = CreateSut();

        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        Assert.False(sut.HasRegistered);
        await time.WaitForTimer(RegistryRetry.First).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        SetValidLease();
        time.Advance(RegistryRetry.First);
        await CalledAsync(2);
        await sut.StopAsync(Cancel);

        Assert.Equal([RegistryOperation.Register, RegistryOperation.Register], Calls.Take(2).Select(x => x.Operation));
        Assert.True(sut.HasRegistered);
    }

    [Theory]
    [InlineData("contract")]
    [InlineData("instance")]
    [InlineData("zero")]
    [InlineData("overflow")]
    public async Task AHeartbeatWithAnInvalidV1Lease_RegistersAgain(string invalid)
    {
        var sut = CreateSut();
        await sut.StartAsync(Cancel);
        await CalledAsync(1);
        await time.WaitForTimer(Interval).WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        var milliseconds = invalid switch
        {
            "overflow" => long.MaxValue,
            "zero" => 0,
            _ => (long)Interval.TotalMilliseconds,
        };
        SetInvalidLease(invalid, milliseconds);
        var invalidLease = Lease();
        client.Setup(x => x.HeartbeatAsync(It.IsAny<Guid>(), It.IsAny<RegistryHeartbeat>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, RegistryHeartbeat heartbeat, CancellationToken _) =>
            {
                Record(RegistryOperation.Heartbeat, heartbeat: heartbeat);
                return invalidLease;
            });
        time.Advance(Interval);
        await CalledAsync(2);
        SetValidLease();
        await CalledAsync(3);
        await sut.StopAsync(Cancel);

        Assert.Equal([RegistryOperation.Register, RegistryOperation.Heartbeat, RegistryOperation.Register], Calls.Take(3).Select(x => x.Operation));
        Assert.True(sut.HasRegistered);
    }

    private void SetInvalidLease(string invalid, long milliseconds)
    {
        leaseIntervalMilliseconds = milliseconds;
        if (invalid == "contract")
        {
            leaseContract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = "2.0" };
        }
        else if (invalid == "instance")
        {
            leaseInstance = Guid.NewGuid();
        }
    }

    private void SetValidLease()
    {
        leaseContract = V1;
        leaseInstance = InstanceId;
        leaseIntervalMilliseconds = (long)Interval.TotalMilliseconds;
    }

    private sealed class TimerObservingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly ConcurrentDictionary<TimeSpan, int> registrations = new();
        private readonly ConcurrentDictionary<(TimeSpan Due, int Ordinal), TaskCompletionSource> waiting = new();

        public Task WaitForTimer(TimeSpan dueTime, int ordinal = 1)
        {
            var signal = waiting.GetOrAdd((dueTime, ordinal), _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
            if (registrations.TryGetValue(dueTime, out var count) && count >= ordinal)
            {
                signal.TrySetResult();
            }

            return signal.Task;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            var ordinal = registrations.AddOrUpdate(dueTime, 1, (_, count) => count + 1);
            if (waiting.TryGetValue((dueTime, ordinal), out var signal))
            {
                signal.TrySetResult();
            }

            return timer;
        }
    }
}

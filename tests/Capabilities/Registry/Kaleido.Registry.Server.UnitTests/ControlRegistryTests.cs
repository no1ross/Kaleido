using Kaleido.Contracts.Registry.V1;
using static Kaleido.Registry.Server.UnitTests.RegistryTestData;

namespace Kaleido.Registry.Server.UnitTests;

// #553: an instance registers, heartbeats and deregisters; each is checked against who may register the
// service, the registry keeps one record per service version and revision, and a heartbeat or a
// deregistration is one conditional write.
public sealed class ControlRegistryTests : SutFixture
{
    private static readonly RegistryCaller RadiologyCaller = new("radiology-client", []);
    private static readonly RegistryCaller MemberCaller = new("member-client", []);
    private static readonly RegistryCaller Nobody = new(null, []);
    private static readonly string[] RadiologyOnly = ["radiology"];
    private static RegistryContractDescriptor Contract => new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static TransportRouteDefinition HttpRoute => new() { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/" } };

    private readonly Mock<IKaleidoRegistryStore> store = new();
    private readonly Mock<IRegistryCache> cache = new();
    private readonly Mock<IRegistryRegistrants> registrants = new();
    private readonly Mock<IRegistryTransportPublicationValidator> httpValidator = new();
    private readonly Mock<IRegistryTransportPublicationValidator> grpcValidator = new();
    private KaleidoServerOptions serverOptions = new();
    private readonly FakeTimeProvider time = new(Start);
    private static readonly KaleidoRegistryOptions Options = new();

    public ControlRegistryTests()
    {
        httpValidator.SetupGet(x => x.Transport).Returns("http");
        httpValidator.Setup(x => x.DefaultRoute(It.IsAny<RegistryRegistration>())).Returns(HttpRoute);
        grpcValidator.SetupGet(x => x.Transport).Returns("grpc");
        cache.Setup(x => x.InvalidateViewAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        registrants.Setup(x => x.MayRegister(RadiologyCaller, "radiology")).Returns(true);
        registrants.Setup(x => x.ServicesOf(It.IsAny<RegistryCaller>())).Returns([]);
        registrants.Setup(x => x.ServicesOf(RadiologyCaller)).Returns(RadiologyOnly);
        store.Setup(x => x.GetOrSetCurrentVersionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string version, CancellationToken _) => version);
    }

    private ControlRegistry CreateSut(IEnumerable<IRegistryTransportPublicationValidator>? validators = null) =>
        new(store.Object, cache.Object, Options, registrants.Object, serverOptions,
            validators ?? [httpValidator.Object, grpcValidator.Object], time);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static RegistryRegistration Registration(string version = "2026-11", Guid? instance = null) =>
        new()
        {
            Contract = Contract,
            Service = new ServiceReference { Name = "radiology", Version = version },
            BuildVersion = "1.0.0-preview.1",
            InstanceId = instance ?? Guid.NewGuid(),
            Processes = [ProcessorWith("radiology", "OrderScanStep")],
            Queryables = [SourceWith("radiology", "ScanSource")],
        };

    private static RegistryHeartbeat Heartbeat(bool healthy = true) => new() { Contract = Contract, Healthy = healthy };

    private static RegistryLease ExpectedLease(Guid id, DateTimeOffset now) => new()
    {
        Contract = Contract,
        InstanceId = id,
        HeartbeatIntervalMilliseconds = (long)Options.HeartbeatInterval.TotalMilliseconds,
        LeaseUntilUtc = now + Options.Lease,
    };

    private static RouteDefinition Route(RegistryRegistration registration, params TransportRouteDefinition[] transports) =>
        new() { Service = registration.Service, Transports = transports };

    [Fact]
    public async Task Register_StoresTheVersionsRecord_TheInstance_AndTheCurrentVersion_AndLeasesIt()
    {
        RegistryRegistrationRecord? stored = null;
        RegistryDocument? published = null;
        RegistryInstanceRecord? instance = null;
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<RegistryDocument>(), Cancel))
            .Callback((RegistryRegistrationRecord r, RegistryDocument c, CancellationToken _) => (stored, published) = (r, c))
            .Returns(Task.CompletedTask);
        store.Setup(x => x.SaveInstanceAsync(It.IsAny<RegistryInstanceRecord>(), Cancel))
            .Callback((RegistryInstanceRecord r, CancellationToken _) => instance = r).Returns(Task.CompletedTask);
        var registration = Registration();
        registration = registration with
        {
            Processes = [Assert.Single(registration.Processes) with { Bindings = [Http("execute", "POST", "/processes/execute")] }],
            Queryables = [Assert.Single(registration.Queryables) with { Bindings = [Http("query", "POST", "/queryable/scansource/query")] }],
        };

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal(RegistryAnswerKind.Leased, answer.Kind);
        Assert.Equal(ExpectedLease(registration.InstanceId, Start), answer.Lease);
        Assert.NotNull(stored);
        Assert.NotNull(published);
        Assert.Equal(("radiology", "2026-11", "1.0.0-preview.1", Start), (stored.ServiceName, stored.ServiceVersion, stored.BuildVersion, stored.RegisteredUtc));
        Assert.Equal(registration.Service, Assert.Single(published.Services).Id);
        Assert.Equal(RegistryAvailabilityNames.NotReported, Assert.Single(published.Services).Availability.Status);
        Assert.Equal(registration.Processes, Assert.Single(published.Services).Processes);
        Assert.Equal(registration.Queryables, Assert.Single(published.Services).Queryables);
        Assert.Equal(HttpRoute, Assert.Single(Assert.Single(published.Routing).Transports));
        Assert.Equal("/processes/execute", Assert.Single(Assert.Single(Assert.Single(published.Services).Processes).Bindings).Http?.Path);
        Assert.Equal("/queryable/scansource/query", Assert.Single(Assert.Single(Assert.Single(published.Services).Queryables).Bindings).Http?.Path);
        Assert.Equal(new RegistryInstanceRecord { InstanceId = registration.InstanceId, ServiceName = "radiology", ServiceVersion = "2026-11", BuildVersion = stored.BuildVersion, RegisteredUtc = Start, LastHeartbeatUtc = Start }, instance);
        store.Verify(x => x.GetOrSetCurrentVersionAsync("radiology", "2026-11", Cancel), Times.Once);
        cache.Verify(x => x.InvalidateViewAsync(Cancel), Times.Once);
        httpValidator.Verify(x => x.DefaultRoute(registration), Times.Once);
        httpValidator.Verify(x => x.Validate(registration, It.Is<TransportRouteDefinition>(route => route.Http!.BasePath == "/")), Times.Once);
    }

    // Instances of the same build name one immutable publication: the store keeps one record for it.
    [Fact]
    public async Task Register_TwoInstancesOfOneBuild_ShareTheBuildVersion()
    {
        var builds = new List<string>();
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<RegistryDocument>(), Cancel))
            .Callback((RegistryRegistrationRecord r, RegistryDocument _, CancellationToken _) => builds.Add(r.BuildVersion))
            .Returns(Task.CompletedTask);
        await CreateSut().RegisterAsync(Registration(), RadiologyCaller, Cancel);
        await CreateSut().RegisterAsync(Registration(), RadiologyCaller, Cancel);
        Assert.Single(builds.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Register_AChangedTransportBinding_UsesTheBuildVersionProvidedByTheService()
    {
        var builds = new List<string>();
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<RegistryDocument>(), Cancel))
            .Callback((RegistryRegistrationRecord record, RegistryDocument _, CancellationToken _) => builds.Add(record.BuildVersion))
            .Returns(Task.CompletedTask);
        await CreateSut().RegisterAsync(Registration(), RadiologyCaller, Cancel);
        var next = Registration() with { BuildVersion = "1.0.0-preview.2" };
        await CreateSut().RegisterAsync(next with { Routing = [Route(next, HttpRoute, new TransportRouteDefinition { Transport = "grpc" })] }, RadiologyCaller, Cancel);
        Assert.Equal(["1.0.0-preview.1", "1.0.0-preview.2"], builds);
    }

    [Fact]
    public async Task Register_TransportNamesAreNormalizedWithoutChangingTheSubmittedRoute()
    {
        RegistryDocument? published = null;
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<RegistryDocument>(), Cancel))
            .Callback((RegistryRegistrationRecord _, RegistryDocument document, CancellationToken _) => published = document)
            .Returns(Task.CompletedTask);
        var registration = Registration();
        registration = registration with { Routing = [Route(registration, HttpRoute with { Transport = "HTTP" })] };

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal(RegistryAnswerKind.Leased, answer.Kind);
        Assert.Equal("http", Assert.Single(Assert.Single(Assert.IsType<RegistryDocument>(published).Routing).Transports).Transport);
        Assert.Equal("HTTP", Assert.Single(Assert.Single(registration.Routing).Transports).Transport);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("grpc")]
    public async Task Register_ADeclaredTransportWithoutAnInstalledValidator_IsRefused(string transport)
    {
        var registration = Registration();
        registration = registration with { Routing = [Route(registration, new TransportRouteDefinition { Transport = transport })] };
        var answer = await CreateSut([httpValidator.Object]).RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_CapabilitiesWithoutADeclaredTransportOrInstalledValidator_AreRefused()
    {
        var answer = await CreateSut([]).RegisterAsync(Registration(), RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_DuplicateValidatorsForADeclaredTransport_AreRefused()
    {
        var registration = Registration();
        registration = registration with { Routing = [Route(registration, HttpRoute)] };
        var answer = await CreateSut([httpValidator.Object, httpValidator.Object]).RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_QueryableOnlyWithoutAnInstalledValidator_IsRefused()
    {
        var answer = await CreateSut([]).RegisterAsync(Registration() with { Processes = [] }, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_AnEmptyPublicationWithoutAnInstalledValidator_HasNoFabricatedRoute()
    {
        RegistryDocument? published = null;
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<RegistryDocument>(), Cancel))
            .Callback((RegistryRegistrationRecord _, RegistryDocument catalog, CancellationToken _) => published = catalog)
            .Returns(Task.CompletedTask);
        store.Setup(x => x.SaveInstanceAsync(It.IsAny<RegistryInstanceRecord>(), Cancel)).Returns(Task.CompletedTask);
        var answer = await CreateSut([]).RegisterAsync(Registration() with { Processes = [], Queryables = [] }, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Leased, answer.Kind);
        Assert.NotNull(published);
        Assert.Empty(Assert.Single(published.Routing).Transports);
    }

    [Theory]
    [InlineData("null entry")]
    [InlineData("empty name")]
    [InlineData("duplicate")]
    public async Task Register_InvalidTransportDeclarations_AreRefusedBeforeStorage(string kind)
    {
        var transports = kind switch
        {
            "null entry" => new TransportRouteDefinition[] { null! },
            "empty name" => [new TransportRouteDefinition { Transport = "" }],
            _ => [HttpRoute, HttpRoute],
        };
        var registration = Registration();
        registration = registration with { Routing = [Route(registration, transports)] };
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Register_MalformedSteps_AreDelegatedForValidationWithoutCrashing(bool nullEntry)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with
        {
            Processes = [process with { Steps = nullEntry ? [null!] : [new StepDefinition { Id = "Invalid", Availability = new StepAvailabilityDefinition(), Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation }, Inputs = null! }] }],
        };
        httpValidator.Setup(x => x.Validate(registration, It.IsAny<TransportRouteDefinition>())).Returns("Invalid process inputs.");
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        httpValidator.Verify(x => x.Validate(registration, It.IsAny<TransportRouteDefinition>()), Times.Once);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_GrpcBindingWithoutAnInstalledTransportRoute_IsRefused()
    {
        var registration = Registration();
        registration = registration with
        {
            Processes = [Assert.Single(registration.Processes) with
            {
                Bindings = [new BindingDefinition
                {
                    Transport = "grpc",
                    Operation = "execute",
                    Grpc = new GrpcBindingDefinition { Service = "kaleido.grpc.v1.KaleidoProcess", Method = "Execute" },
                }],
            }],
        };
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_NullCapabilityBindings_AreRefusedBeforeStorage(bool queryable)
    {
        var registration = Registration();
        registration = queryable
            ? registration with { Queryables = [Assert.Single(registration.Queryables) with { Bindings = [null!] }] }
            : registration with { Processes = [Assert.Single(registration.Processes) with { Bindings = [null!] }] };

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_UndeclaredNestedTransportBindings_AreRefused(bool queryView)
    {
        var registration = Registration();
        var binding = new BindingDefinition
        {
            Transport = "grpc",
            Operation = queryView ? "query" : "execute",
            Grpc = new GrpcBindingDefinition
            {
                Service = queryView ? "kaleido.queryable.v1.KaleidoQueryable" : "kaleido.process.v1.KaleidoProcess",
                Method = queryView ? "Query" : "Execute",
            },
        };
        if (queryView)
        {
            var source = SourceWith("radiology", "ScanSource", "Recent");
            registration = registration with
            {
                Queryables = [source with { Views = [Assert.Single(source.Views) with { Bindings = [binding] }] }],
            };
        }
        else
        {
            var process = Assert.Single(registration.Processes);
            registration = registration with
            {
                Processes = [process with { Steps = [Assert.Single(process.Steps) with { Bindings = [binding] }] }],
            };
        }

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_AnInvalidGrpcRouteFromItsValidator_IsRefused()
    {
        var registration = Registration();
        registration = registration with { Routing = [Route(registration, new TransportRouteDefinition { Transport = "grpc" })] };
        grpcValidator.Setup(x => x.Validate(registration, It.IsAny<TransportRouteDefinition>())).Returns("Unsafe transport route.");
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        grpcValidator.Verify(x => x.Validate(registration, Assert.Single(Assert.Single(registration.Routing).Transports)), Times.Once);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_AnInvalidRouteFromItsValidator_IsRefused()
    {
        var registration = Registration();
        registration = registration with { Routing = [Route(registration, HttpRoute)] };
        httpValidator.Setup(x => x.Validate(registration, It.IsAny<TransportRouteDefinition>())).Returns("Unsafe transport route.");
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    private static BindingDefinition Http(string operation, string method, string path) => new()
    {
        Transport = "http",
        Operation = operation,
        Http = new HttpBindingDefinition { Method = method, Path = path },
    };

    public static TheoryData<string> InvalidRegistrations() =>
        ["no contract", "bad contract", "null service", "no version", "bad version", "no build", "bad build", "bad name", "empty instance", "wrong route", "null processes", "null queryables", "null routing", "null route", "multiple routes", "null transports", "duplicate transports"];

    [Theory]
    [MemberData(nameof(InvalidRegistrations))]
    public async Task Register_AnInvalidRegistration_IsRefused_AndNothingIsStored(string problem)
    {
        var registration = Registration();
        registration = problem switch
        {
            "no contract" => registration with { Contract = null! },
            "bad contract" => registration with { Contract = Contract with { Version = "2.0" } },
            "null service" => registration with { Service = null! },
            "no version" => registration with { Service = registration.Service with { Version = "" } },
            "bad version" => registration with { Service = registration.Service with { Version = "-1" } },
            "no build" => registration with { BuildVersion = "" },
            "bad build" => registration with { BuildVersion = "-1" },
            "bad name" => registration with { Service = registration.Service with { Name = "Radiology!" } },
            "empty instance" => registration with { InstanceId = Guid.Empty },
            "wrong route" => registration with { Routing = [new RouteDefinition { Service = new ServiceReference { Name = "member", Version = "2026-11" }, Transports = [HttpRoute] }] },
            "null processes" => registration with { Processes = null! },
            "null queryables" => registration with { Queryables = null! },
            "null routing" => registration with { Routing = null! },
            "null route" => registration with { Routing = [Route(registration, HttpRoute), null!] },
            "multiple routes" => registration with { Routing = [Route(registration, HttpRoute), Route(registration, HttpRoute)] },
            "null transports" => registration with { Routing = [new RouteDefinition { Service = registration.Service, Transports = null! }] },
            _ => registration with { Routing = [Route(registration, HttpRoute, HttpRoute)] },
        };
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("wrong kind")]
    [InlineData("missing lookup")]
    [InlineData("missing service")]
    [InlineData("bad name")]
    [InlineData("bad version")]
    public async Task Register_ADeclaredLookupWithoutAValidTarget_IsRefusedBeforeStorage(string problem)
    {
        var registration = Registration();
        var processor = Assert.Single(registration.Processes);
        var source = new ValueSourceDefinition
        {
            Kind = "lookup",
            Lookup = new LookupSourceDefinition
            {
                Service = new ServiceReference { Name = "member", Version = "1" },
                Queryable = "MemberSource",
                ValueField = "Id",
                Group = "member",
            },
        };
        source = problem switch
        {
            "wrong kind" => source with { Kind = "other" },
            "missing lookup" => source with { Lookup = null! },
            "missing service" => source with { Lookup = source.Lookup with { Service = null! } },
            "bad name" => source with { Lookup = source.Lookup with { Service = source.Lookup.Service with { Name = "member!" } } },
            _ => source with { Lookup = source.Lookup with { Service = source.Lookup.Service with { Version = "" } } },
        };
        var step = new StepDefinition
        {
            Id = "FindMember",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
            Inputs = [new ValueDefinition
            {
                Id = "MemberId", Presence = new PresenceDefinition { Required = true, Nullable = false },
                Schema = new ValueSchema { Type = "string" }, ValueSource = source,
            }],
        };
        registration = registration with { Processes = [processor with { Steps = [step] }] };
        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);
        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_ByACallerNotMappedToTheService_IsRefused(bool anonymous)
    {
        var answer = await CreateSut().RegisterAsync(Registration(), anonymous ? Nobody : MemberCaller, Cancel);
        Assert.Equal((RegistryAnswerKind.NotAllowed, RegistryErrorCodes.RegistrantNotAllowed), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
        cache.VerifyNoOtherCalls();
    }

    // AuthorizationMode None: nothing is enforced, development only.
    [Fact]
    public async Task WhenAuthorizationIsNotEnforced_AnyCallerMayRegister_RenewAndRemove()
    {
        serverOptions = new KaleidoServerOptions { AuthorizationMode = KaleidoAuthorizationMode.None };
        var id = Guid.NewGuid();
        store.Setup(x => x.RenewInstanceAsync(id, Start, true, null, Cancel)).ReturnsAsync(RegistryInstanceChange.Done);
        store.Setup(x => x.RemoveInstanceAsync(id, null, Cancel)).ReturnsAsync(RegistryInstanceChange.Done);
        Assert.Equal(RegistryAnswerKind.Leased, (await CreateSut().RegisterAsync(Registration(), Nobody, Cancel)).Kind);
        Assert.Equal(RegistryAnswerKind.Leased, (await CreateSut().HeartbeatAsync(id, Heartbeat(), Nobody, Cancel)).Kind);
        Assert.Equal(RegistryAnswerKind.Removed, (await CreateSut().DeregisterAsync(id, Nobody, Cancel)).Kind);
    }

    // One conditional write, with the services the caller may register.
    [Fact]
    public async Task Heartbeat_RenewsTheLease_InOneConditionalWrite()
    {
        var id = Guid.NewGuid();
        time.Advance(TimeSpan.FromSeconds(10));
        store.Setup(x => x.RenewInstanceAsync(id, time.GetUtcNow(), false, RadiologyOnly, Cancel)).ReturnsAsync(RegistryInstanceChange.Done);
        var answer = await CreateSut().HeartbeatAsync(id, Heartbeat(false), RadiologyCaller, Cancel);
        Assert.Equal(ExpectedLease(id, time.GetUtcNow()), answer.Lease);
        store.Verify(x => x.RenewInstanceAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<bool>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<CancellationToken>()), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HeartbeatAndDeregister_NullAllowedServicesNeverBecomeUnrestricted()
    {
        registrants.Setup(x => x.ServicesOf(MemberCaller)).Returns((IReadOnlyCollection<string>?)null!);
        var id = Guid.NewGuid();
        await CreateSut().HeartbeatAsync(id, Heartbeat(), MemberCaller, Cancel);
        await CreateSut().DeregisterAsync(id, MemberCaller, Cancel);
        store.Verify(x => x.RenewInstanceAsync(id, Start, true, Array.Empty<string>(), Cancel), Times.Once);
        store.Verify(x => x.RemoveInstanceAsync(id, Array.Empty<string>(), Cancel), Times.Once);
    }

    [Fact]
    public async Task Heartbeat_UnsupportedContract_IsRefusedBeforeStorage()
    {
        var answer = await CreateSut().HeartbeatAsync(Guid.NewGuid(), Heartbeat() with { Contract = Contract with { Name = "other" } }, RadiologyCaller, Cancel);
        Assert.Equal(RegistryAnswerKind.Invalid, answer.Kind);
        store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(RegistryInstanceChange.Unknown, RegistryErrorCodes.InstanceUnknown)]
    [InlineData(RegistryInstanceChange.NotAllowed, RegistryErrorCodes.RegistrantNotAllowed)]
    public async Task HeartbeatAndDeregister_TheStoreRefusing_IsAnswered(RegistryInstanceChange change, string code)
    {
        var kind = change == RegistryInstanceChange.Unknown ? RegistryAnswerKind.Unknown : RegistryAnswerKind.NotAllowed;
        store.Setup(x => x.RenewInstanceAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<bool>(), It.IsAny<IReadOnlyCollection<string>?>(), Cancel)).ReturnsAsync(change);
        store.Setup(x => x.RemoveInstanceAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<string>?>(), Cancel)).ReturnsAsync(change);
        var heartbeat = await CreateSut().HeartbeatAsync(Guid.NewGuid(), Heartbeat(), MemberCaller, Cancel);
        var deregister = await CreateSut().DeregisterAsync(Guid.NewGuid(), MemberCaller, Cancel);
        Assert.Equal((kind, code), (heartbeat.Kind, heartbeat.Code));
        Assert.Equal((kind, code), (deregister.Kind, deregister.Code));
        store.Verify(x => x.RenewInstanceAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<bool>(), Array.Empty<string>(), Cancel), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Deregister_RemovesTheInstance_InOneConditionalWrite()
    {
        var id = Guid.NewGuid();
        store.Setup(x => x.RemoveInstanceAsync(id, RadiologyOnly, Cancel)).ReturnsAsync(RegistryInstanceChange.Done);
        var answer = await CreateSut().DeregisterAsync(id, RadiologyCaller, Cancel);
        Assert.Same(RegistryAnswer.Removed, answer);
        cache.Verify(x => x.InvalidateViewAsync(Cancel), Times.Once);
    }
}

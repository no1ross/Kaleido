using static Kaleido.Registry.Server.UnitTests.RegistryTestData;

namespace Kaleido.Registry.Server.UnitTests;

// #553: an instance registers, heartbeats and deregisters; each is checked against who may register the
// service, the registry keeps one record per service version and revision, and a heartbeat or a
// deregistration is one conditional write.
public sealed class ControlRegistryTests
    : SutFixture
{
    private static readonly RegistryCaller RadiologyCaller = new("radiology-client", []);
    private static readonly RegistryCaller MemberCaller = new("member-client", []);
    private static readonly RegistryCaller Nobody = new(null, []);
    private static readonly string[] RadiologyOnly = ["radiology"];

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
        httpValidator.Setup(x => x.DefaultRoute(It.IsAny<RegistryInstanceRegistration>()))
            .Returns(new RegistryTransportRoute { Transport = "http", GatewayRoute = "/" });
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

    private static RegistryInstanceRegistration Registration(string version = "2026-11", Guid? instance = null) =>
        new()
        {
            ServiceName = "radiology",
            ServiceVersion = version,
            BuildVersion = "1.0.0-preview.1",
            InstanceId = instance ?? Guid.NewGuid(),
            Processes = [ProcessorWith("radiology", "OrderScanStep")],
            Queryables = [SourceWith("radiology", "ScanSource")],
        };

    [Fact]
    public async Task Register_StoresTheVersionsRecord_TheInstance_AndTheCurrentVersion_AndLeasesIt()
    {
        RegistryRegistrationRecord? stored = null;
        KaleidoRegistry? published = null;
        RegistryInstanceRecord? instance = null;
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<KaleidoRegistry>(), Cancel))
            .Callback((RegistryRegistrationRecord r, KaleidoRegistry c, CancellationToken _) => (stored, published) = (r, c))
            .Returns(Task.CompletedTask);
        store.Setup(x => x.SaveInstanceAsync(It.IsAny<RegistryInstanceRecord>(), Cancel)).Callback((RegistryInstanceRecord r, CancellationToken _) => instance = r).Returns(Task.CompletedTask);
        var registration = Registration();
        registration = registration with
        {
            Processes = [Assert.Single(registration.Processes) with { Bindings = Http("execute", "POST", "/processes/execute") }],
            Queryables = [Assert.Single(registration.Queryables) with { Bindings = Http("query", "POST", "/queryable/scansource/query") }],
        };

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal(RegistryAnswerKind.Leased, answer.Kind);
        Assert.Equal(new RegistryLease { InstanceId = registration.InstanceId, HeartbeatInterval = Options.HeartbeatInterval, LeaseUntilUtc = Start + Options.Lease }, answer.Lease);
        Assert.NotNull(stored);
        Assert.NotNull(published);
        Assert.Equal(("radiology", "2026-11", "1.0.0-preview.1", Start), (stored.ServiceName, stored.ServiceVersion, stored.BuildVersion, stored.RegisteredUtc));
        var capabilities = published;
        Assert.Equal("2026-11", Assert.Single(capabilities.Processes).ServiceVersion);
        Assert.Equal("2026-11", Assert.Single(capabilities.Queryables).ServiceVersion);
        Assert.Equal(new RegistryTransportRoute { Transport = "http", GatewayRoute = "/" }, Assert.Single(Assert.Single(capabilities.Routes).Transports));
        Assert.Equal("/processes/execute", Assert.Single(Assert.Single(capabilities.Processes).Bindings.Http).Path);
        Assert.Equal("/queryable/scansource/query", Assert.Single(Assert.Single(capabilities.Queryables).Bindings.Http).Path);
        Assert.Equal(new RegistryInstanceRecord { InstanceId = registration.InstanceId, ServiceName = "radiology", ServiceVersion = "2026-11", BuildVersion = stored.BuildVersion, RegisteredUtc = Start, LastHeartbeatUtc = Start }, instance);
        store.Verify(x => x.GetOrSetCurrentVersionAsync("radiology", "2026-11", Cancel), Times.Once);
        cache.Verify(x => x.InvalidateViewAsync(Cancel), Times.Once);
        httpValidator.Verify(x => x.DefaultRoute(registration), Times.Once);
        httpValidator.Verify(x => x.Validate(registration, It.Is<RegistryTransportRoute>(route => route.GatewayRoute == "/")), Times.Once);
    }

    // Instances of the same build name one immutable publication: the store keeps one record for it.
    [Fact]
    public async Task Register_TwoInstancesOfOneBuild_ShareTheBuildVersion()
    {
        var builds = new List<string>();
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<KaleidoRegistry>(), Cancel))
            .Callback((RegistryRegistrationRecord r, KaleidoRegistry _, CancellationToken _) => builds.Add(r.BuildVersion))
            .Returns(Task.CompletedTask);

        await CreateSut().RegisterAsync(Registration(), RadiologyCaller, Cancel);
        await CreateSut().RegisterAsync(Registration(), RadiologyCaller, Cancel);

        Assert.Single(builds.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Register_AChangedTransportBinding_UsesTheBuildVersionProvidedByTheService()
    {
        var builds = new List<string>();
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<KaleidoRegistry>(), Cancel))
            .Callback((RegistryRegistrationRecord record, KaleidoRegistry _, CancellationToken _) => builds.Add(record.BuildVersion))
            .Returns(Task.CompletedTask);

        await CreateSut().RegisterAsync(Registration(), RadiologyCaller, Cancel);
        await CreateSut().RegisterAsync(Registration() with
        {
            BuildVersion = "1.0.0-preview.2",
            Transports =
            [
                new RegistryTransportRoute { Transport = "http", GatewayRoute = "/" },
                new RegistryTransportRoute { Transport = "grpc", GatewayRoute = "/grpc/radiology/2026-11" },
            ],
        }, RadiologyCaller, Cancel);

        Assert.Equal(["1.0.0-preview.1", "1.0.0-preview.2"], builds);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("grpc")]
    public async Task Register_ADeclaredTransportWithoutAnInstalledValidator_IsRefused(string transport)
    {
        var registration = Registration() with { Transports = [new RegistryTransportRoute { Transport = transport, GatewayRoute = "/" }] };

        var answer = await CreateSut([httpValidator.Object]).RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_CapabilitiesWithoutADeclaredTransportOrInstalledValidator_AreRefused()
    {
        var answer = await CreateSut([]).RegisterAsync(Registration(), RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_DuplicateValidatorsForADeclaredTransport_AreRefused()
    {
        var registration = Registration() with { Transports = [new RegistryTransportRoute { Transport = "http", GatewayRoute = "/" }] };

        var answer = await CreateSut([httpValidator.Object, httpValidator.Object]).RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_QueryableOnlyWithoutAnInstalledValidator_IsRefused()
    {
        var registration = Registration() with { Processes = [] };

        var answer = await CreateSut([]).RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_AnEmptyPublicationWithoutAnInstalledValidator_HasNoFabricatedRoute()
    {
        KaleidoRegistry? published = null;
        store.Setup(x => x.AddRegistrationAsync(It.IsAny<RegistryRegistrationRecord>(), It.IsAny<KaleidoRegistry>(), Cancel))
            .Callback((RegistryRegistrationRecord _, KaleidoRegistry catalog, CancellationToken _) => published = catalog)
            .Returns(Task.CompletedTask);
        store.Setup(x => x.SaveInstanceAsync(It.IsAny<RegistryInstanceRecord>(), Cancel)).Returns(Task.CompletedTask);
        var registration = Registration() with { Processes = [], Queryables = [] };

        var answer = await CreateSut([]).RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal(RegistryAnswerKind.Leased, answer.Kind);
        Assert.NotNull(published);
        Assert.Empty(Assert.Single(published.Routes).Transports);
    }

    [Theory]
    [InlineData("null entry")]
    [InlineData("empty name")]
    [InlineData("duplicate")]
    public async Task Register_InvalidTransportDeclarations_AreRefusedBeforeStorage(string kind)
    {
        var route = new RegistryTransportRoute { Transport = "http", GatewayRoute = "/" };
        var transports = kind switch
        {
            "null entry" => new RegistryTransportRoute[] { null! },
            "empty name" => [new RegistryTransportRoute { Transport = "", GatewayRoute = "/" }],
            _ => [route, route],
        };
        var registration = Registration() with { Transports = transports };

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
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
            Processes = [process with { Steps = nullEntry ? [null!] : [new ProcessStepResponse { Name = "Invalid", Fields = null! }] }],
        };
        httpValidator.Setup(x => x.Validate(registration, It.IsAny<RegistryTransportRoute>())).Returns("Invalid process fields.");

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        httpValidator.Verify(x => x.Validate(registration, It.IsAny<RegistryTransportRoute>()), Times.Once);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_AnInvalidGrpcRouteFromItsValidator_IsRefused()
    {
        var registration = Registration() with { Transports = [new RegistryTransportRoute { Transport = "grpc", GatewayRoute = "/grpc/radiology/../2026-11" }] };
        grpcValidator.Setup(x => x.Validate(registration, It.IsAny<RegistryTransportRoute>())).Returns("Unsafe transport route.");

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        grpcValidator.Verify(x => x.Validate(registration, Assert.Single(registration.Transports)), Times.Once);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_AnInvalidRouteFromItsValidator_IsRefused()
    {
        var registration = Registration() with { Transports = [new RegistryTransportRoute { Transport = "http", GatewayRoute = "/unsafe" }] };
        httpValidator.Setup(x => x.Validate(registration, It.IsAny<RegistryTransportRoute>())).Returns("Unsafe transport route.");

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        httpValidator.Verify(x => x.Validate(registration, Assert.Single(registration.Transports)), Times.Once);
        store.VerifyNoOtherCalls();
    }

    private static RegistryTransportBindings Http(string operation, string method, string path) => new()
    {
        Http = [new RegistryHttpOperation { Operation = operation, Method = method, Path = path }],
    };

    public static TheoryData<string> InvalidRegistrations() => ["no version", "bad version", "no build", "bad build", "bad name", "empty instance", "another service", "null processes", "null queryables", "null transports"];

    [Theory]
    [MemberData(nameof(InvalidRegistrations))]
    public async Task Register_AnInvalidRegistration_IsRefused_AndNothingIsStored(string problem)
    {
        var registration = problem switch
        {
            "no version" => Registration(version: string.Empty),
            "bad version" => Registration(version: "-1"),
            "no build" => Registration() with { BuildVersion = string.Empty },
            "bad build" => Registration() with { BuildVersion = "-1" },
            "bad name" => Registration() with { ServiceName = "Radiology!" },
            "empty instance" => Registration(instance: Guid.Empty),
            "null processes" => Registration() with { Processes = null! },
            "null queryables" => Registration() with { Queryables = null! },
            "null transports" => Registration() with { Transports = null! },
            _ => Registration() with { Queryables = [SourceWith("member", "MemberSource")] },
        };

        var answer = await CreateSut().RegisterAsync(registration, RadiologyCaller, Cancel);

        Assert.Equal((RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration), (answer.Kind, answer.Code));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_ADeclaredLookupWithoutAValidTargetVersion_IsRefusedBeforeStorage()
    {
        var registration = Registration();
        var processor = Assert.Single(registration.Processes);
        var step = new ProcessStepResponse
        {
            Name = "FindMember",
            Fields = [new ProcessFieldMetadata
            {
                Name = "MemberId",
                DataType = new DataTypeMetadata("string"),
                Lookup = new ProcessFieldLookup
                {
                    ServiceName = "member",
                    ServiceVersion = string.Empty,
                    Source = "MemberSource",
                    Field = "Id",
                    Group = "member",
                },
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

        Assert.Equal(RegistryAnswerKind.Leased, (await CreateSut().RegisterAsync(Registration(), registrant: Nobody, Cancel)).Kind);
        Assert.Equal(RegistryAnswerKind.Leased, (await CreateSut().HeartbeatAsync(id, new RegistryHeartbeat(), registrant: Nobody, Cancel)).Kind);
        Assert.Equal(RegistryAnswerKind.Removed, (await CreateSut().DeregisterAsync(id, registrant: Nobody, Cancel)).Kind);
    }

    // One conditional write, with the services the caller may register.
    [Fact]
    public async Task Heartbeat_RenewsTheLease_InOneConditionalWrite()
    {
        var id = Guid.NewGuid();
        time.Advance(TimeSpan.FromSeconds(10));
        store.Setup(x => x.RenewInstanceAsync(id, time.GetUtcNow(), false, RadiologyOnly, Cancel)).ReturnsAsync(RegistryInstanceChange.Done);

        var answer = await CreateSut().HeartbeatAsync(id, new RegistryHeartbeat { Healthy = false }, RadiologyCaller, Cancel);

        Assert.Equal(new RegistryLease { InstanceId = id, HeartbeatInterval = Options.HeartbeatInterval, LeaseUntilUtc = time.GetUtcNow() + Options.Lease }, answer.Lease);
        store.Verify(x => x.RenewInstanceAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<bool>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<CancellationToken>()), Times.Once);
        cache.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(RegistryInstanceChange.Unknown, RegistryErrorCodes.InstanceUnknown)]
    [InlineData(RegistryInstanceChange.NotAllowed, RegistryErrorCodes.RegistrantNotAllowed)]
    public async Task HeartbeatAndDeregister_TheStoreRefusing_IsAnswered(RegistryInstanceChange change, string code)
    {
        var kind = change == RegistryInstanceChange.Unknown ? RegistryAnswerKind.Unknown : RegistryAnswerKind.NotAllowed;
        store.Setup(x => x.RenewInstanceAsync(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<bool>(), It.IsAny<IReadOnlyCollection<string>?>(), Cancel)).ReturnsAsync(change);
        store.Setup(x => x.RemoveInstanceAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<string>?>(), Cancel)).ReturnsAsync(change);

        var heartbeat = await CreateSut().HeartbeatAsync(Guid.NewGuid(), new RegistryHeartbeat(), MemberCaller, Cancel);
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

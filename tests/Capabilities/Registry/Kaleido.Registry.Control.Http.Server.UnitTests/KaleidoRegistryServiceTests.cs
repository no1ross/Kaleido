using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kaleido.Registry.Control.Http.Server.UnitTests;

public sealed class KaleidoRegistryServiceTests : Kaleido.UnitTests.SutFixture
{
    private static readonly AccessDefinition Radiology = new() { Mode = "restricted", Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["radiology"] }] };
    private static readonly DateTimeOffset GeneratedAt = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);
    private readonly Mock<IKaleidoRegistrySource> source = new();
    private readonly Mock<IKaleidoAuthorizer> authorizer = new();

    public KaleidoRegistryServiceTests()
    {
        source.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Registry(
            [Service("radiology", processes: [Process("radiology", Step("CaptureScanStep", Radiology))]),
             Service("member", queryables: [Queryable("MemberSource")])]));
        authorizer.Setup(x => x.IsEnforced).Returns(false);
    }

    private KaleidoRegistryService CreateSut(ILogger<KaleidoRegistryService>? logger = null, IHttpContextAccessor? accessor = null) =>
        new(source.Object, authorizer.Object, accessor ?? Mock.Of<IHttpContextAccessor>(), logger ?? NullLogger<KaleidoRegistryService>.Instance);

    private static RegistryDocument Registry(IReadOnlyList<ServiceDefinition> services, RegistryDiagnostics? diagnostics = null) => new()
    {
        Contract = new RegistryContractDescriptor { Name = "kaleido-registry", Version = "1.0" },
        Snapshot = new RegistrySnapshot { GeneratedAt = GeneratedAt, Revision = "source-r1" },
        Services = services,
        Diagnostics = diagnostics ?? new RegistryDiagnostics(),
        Routing = [.. services.Select(s => new RouteDefinition { Service = s.Id })],
    };

    private static ServiceDefinition Service(string name, string version = "1", IReadOnlyList<ProcessDefinition>? processes = null, IReadOnlyList<QueryableDefinition>? queryables = null) => new()
    {
        Id = new ServiceReference { Name = name, Version = version },
        Availability = new AvailabilityDefinition { Status = "available" },
        Processes = processes ?? [],
        Queryables = queryables ?? [],
    };

    private static ProcessDefinition Process(string id, params StepDefinition[] steps) => new() { Id = id, Steps = steps, InitialSteps = [.. steps.Select(s => s.Id)] };
    private static StepDefinition Step(string id, AccessDefinition? access = null, IReadOnlyList<ValueDefinition>? inputs = null) => new()
    {
        Id = id,
        Access = access,
        Inputs = inputs ?? [],
        Availability = new StepAvailabilityDefinition(),
        Behavior = new StepBehaviorDefinition { Purpose = "operation" },
    };
    private static QueryableDefinition Queryable(string id, AccessDefinition? access = null, IReadOnlyList<QueryableViewDefinition>? views = null) =>
        new() { Id = id, Access = access, Views = views ?? [], Bindings = [new BindingDefinition { Transport = "http", Operation = "query" }] };
    private static ValueDefinition Input(string id, string service, string queryable, string? view = null, string version = "1") => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = true, Nullable = false },
        Schema = new ValueSchema { Type = "string" },
        ValueSource = new ValueSourceDefinition
        {
            Kind = "lookup",
            Lookup = new LookupSourceDefinition
            {
                Service = new ServiceReference { Name = service, Version = version },
                Queryable = queryable,
                View = view,
                ValueField = "Id",
                Group = id,
            }
        },
    };
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private void AllowEverything()
    {
        authorizer.Setup(x => x.IsEnforced).Returns(true);
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
    }

    [Fact]
    public async Task GetForCaller_UsesOnlyTheFullCentralRegistry()
    {
        var registry = await CreateSut().GetForCallerAsync(refresh: false, Cancel);
        Assert.Equal(["radiology", "member"], registry.Services.Select(x => x.Id.Name));
        Assert.Equal("source-r1", registry.Snapshot.Revision);
        Assert.Equal(GeneratedAt, registry.Snapshot.GeneratedAt);
        source.Verify(x => x.GetAsync(Cancel), Times.Once);
    }

    [Fact]
    public async Task GetForCaller_WithLocalSource_DoesNotReadTheCentralRegistry()
    {
        var local = new Mock<IKaleidoRegistrySource>();
        local.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("local", "2", queryables: [Queryable("Local")])]));
        Assert.Equal("Local", Assert.Single(Assert.Single((await CreateSut().GetForCallerAsync(local.Object, false, Cancel)).Services).Queryables).Id);
        source.Verify(x => x.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetForCaller_WhenRefreshed_AsksTheCentralSourceBeforeReading()
    {
        await CreateSut().GetForCallerAsync(refresh: true, Cancel);
        source.Verify(x => x.RefreshAsync(Cancel), Times.Once);
        source.Verify(x => x.GetAsync(Cancel), Times.Once);
    }

    [Fact]
    public async Task GetForCaller_PreservesTheSourceRevision_WhenNotEnforced()
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([]) with { Snapshot = new RegistrySnapshot { GeneratedAt = GeneratedAt } });
        Assert.Null((await CreateSut().GetForCallerAsync(false, Cancel)).Snapshot.Revision);
    }

    [Fact]
    public async Task GetUnfiltered_ExposesTheFullRegistry_WithoutAskingTheAuthorizer()
    {
        authorizer.Setup(x => x.IsEnforced).Returns(true);
        var registry = await CreateSut().GetUnfilteredAsync(Cancel);
        Assert.Equal(2, registry.Services.Count);
        Assert.Equal("source-r1", registry.Snapshot.Revision);
        authorizer.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetForCaller_WhenEnforced_FiltersStepsAndRelationshipsAndRoutes()
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("clinic", processes: [Process("clinic", Step("start", Radiology), Step("finish") with
            {
                Availability = new StepAvailabilityDefinition { DependsOn = ["start"], AvailableAfter = ["start"], AvailableUntil = ["start"] },
            })]),
            Service("hidden", processes: [Process("hidden", Step("only", Radiology))]),
        ]));
        AllowEverything();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => rule?.Roles.Contains("radiology") != true);
        var filtered = await CreateSut().GetForCallerAsync(false, Cancel);
        var service = Assert.Single(filtered.Services);
        Assert.Equal("clinic", service.Id.Name);
        var step = Assert.Single(Assert.Single(service.Processes).Steps);
        Assert.Equal("finish", step.Id);
        Assert.DoesNotContain("start", Assert.Single(service.Processes).InitialSteps);
        Assert.Empty(step.Availability.DependsOn);
        Assert.Empty(step.Availability.AvailableAfter);
        Assert.Empty(step.Availability.AvailableUntil);
        Assert.Equal("clinic", Assert.Single(filtered.Routing).Service.Name);
        Assert.NotEqual("source-r1", filtered.Snapshot.Revision);
    }

    [Fact]
    public async Task GetForCaller_AuthenticatedSubject_UsesIssuerAndSubjectForRevision()
    {
        AllowEverything();
        using var services = new ServiceCollection().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice", ClaimValueTypes.String, "issuer-a")], "test"))
        };
        var sut = CreateSut(accessor: Mock.Of<IHttpContextAccessor>(x => x.HttpContext == context));
        var first = await sut.GetForCallerAsync(false, Cancel);
        Assert.Equal(first.Snapshot.Revision, (await sut.GetForCallerAsync(false, Cancel)).Snapshot.Revision);
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice", ClaimValueTypes.String, "issuer-b")], "test"));
        Assert.NotEqual(first.Snapshot.Revision, (await sut.GetForCallerAsync(false, Cancel)).Snapshot.Revision);
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bob")], "test"));
        Assert.NotEqual(first.Snapshot.Revision, (await sut.GetForCallerAsync(false, Cancel)).Snapshot.Revision);
    }

    [Fact]
    public async Task GetForCaller_WithoutAStableAuthenticatedSubject_DoesNotReuseAValidator()
    {
        AllowEverything();
        using var services = new ServiceCollection().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var context = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity([], "test")) };
        var sut = CreateSut(accessor: Mock.Of<IHttpContextAccessor>(x => x.HttpContext == context));
        Assert.NotEqual((await sut.GetForCallerAsync(false, Cancel)).Snapshot.Revision, (await sut.GetForCallerAsync(false, Cancel)).Snapshot.Revision);
    }

    [Fact]
    public async Task GetForCaller_LookupAcrossServices_UsesPinnedFullRegistryAndKeepsDeniedInput()
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("clinic", processes: [Process("clinic", Step("start", inputs: [Input("MemberId", "member", "MemberSource"), Input("GhostId", "missing", "Ghost")]))]),
            Service("member", queryables: [Queryable("MemberSource")]),
        ]));
        AllowEverything();
        var step = Assert.Single(Assert.Single((await CreateSut().GetForCallerAsync(false, Cancel)).Services[0].Processes).Steps);
        Assert.NotNull(step.Inputs[0].ValueSource);
        Assert.Null(step.Inputs[1].ValueSource);
        Assert.Equal("pro_not_permitted", step.Inputs[1].Notice?.Code);
    }

    [Fact]
    public async Task GetForCaller_DeniedDirectSource_KeepsAllowedViewWithoutDirectBindings()
    {
        var view = new QueryableViewDefinition
        {
            Id = "card",
            Access = new AccessDefinition { Mode = "anonymous" },
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } }
        };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("clinic", queryables: [Queryable("chart", Radiology, [view])])]));
        AllowEverything();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => rule?.Roles.Contains("radiology") != true);
        var query = Assert.Single(Assert.Single((await CreateSut().GetForCallerAsync(false, Cancel)).Services).Queryables);
        Assert.Empty(query.Bindings);
        Assert.Equal("card", Assert.Single(query.Views).Id);
    }

    [Fact]
    public async Task GetForCaller_DeniedLookupView_DoesNotRemoveItsInput()
    {
        var view = new QueryableViewDefinition
        {
            Id = "private",
            Access = Radiology,
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } }
        };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("clinic", processes: [Process("clinic", Step("start", inputs: [Input("Id", "member", "member", "private")]))]),
            Service("member", queryables: [Queryable("member", views: [view])]),
        ]));
        AllowEverything();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => rule?.Roles.Contains("radiology") != true);
        var input = Assert.Single(Assert.Single(Assert.Single((await CreateSut().GetForCallerAsync(false, Cancel)).Services[0].Processes).Steps).Inputs);
        Assert.Null(input.ValueSource);
        Assert.Equal("pro_not_permitted", input.Notice?.Code);
    }

    [Fact]
    public async Task GetForCaller_UnrepresentableAccess_FailsClosed()
    {
        var unsupported = new AccessDefinition
        {
            Mode = "restricted",
            Requirements = [
            new AccessRequirement { Type = "role", Match = "all", Values = ["a", "b"] }]
        };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("clinic", processes: [Process("clinic", Step("only", unsupported))])]));
        AllowEverything();
        Assert.Empty((await CreateSut().GetForCallerAsync(false, Cancel)).Services);
    }

    [Theory]
    [InlineData("unknown-mode")]
    [InlineData("unknown-requirement")]
    [InlineData("no-requirements")]
    [InlineData("two-roles")]
    [InlineData("two-policies")]
    [InlineData("role-namespace")]
    [InlineData("role-no-values")]
    [InlineData("role-all-multiple")]
    [InlineData("role-unknown-match")]
    [InlineData("policy-not-all")]
    [InlineData("policy-no-values")]
    [InlineData("policy-multiple")]
    [InlineData("policy-other-service")]
    public async Task GetForCaller_UnsupportedRestrictedRequirements_DoNotGrantDiscovery(string shape)
    {
        var role = new AccessRequirement { Type = "role", Match = "any", Values = ["staff"] };
        var policy = new AccessRequirement { Type = "policy-reference", Match = "all", Namespace = "clinic", Values = ["read"] };
        var access = new AccessDefinition
        {
            Mode = shape == "unknown-mode" ? "unexpected" : "restricted",
            Requirements = shape switch
            {
                "unknown-requirement" => [new AccessRequirement { Type = "claim", Match = "all", Values = ["staff"] }],
                "no-requirements" => [],
                "two-roles" => [role, role],
                "two-policies" => [policy, policy],
                "role-namespace" => [role with { Namespace = "clinic" }],
                "role-no-values" => [role with { Values = [] }],
                "role-all-multiple" => [role with { Match = "all", Values = ["staff", "admin"] }],
                "role-unknown-match" => [role with { Match = "unknown" }],
                "policy-not-all" => [policy with { Match = "any" }],
                "policy-no-values" => [policy with { Values = [] }],
                "policy-multiple" => [policy with { Values = ["read", "write"] }],
                "policy-other-service" => [policy with { Namespace = "other" }],
                _ => [role],
            },
        };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("clinic", processes: [Process("clinic", Step("secret", access))])]));
        AllowEverything();
        Assert.Empty((await CreateSut().GetForCallerAsync(false, Cancel)).Services);
        authorizer.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetForCaller_MoreThanOneEntryProcessor_IsAConfigurationError()
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("clinic", processes: [Process("clinic") with { EntryPoint = true }]),
            Service("radiology", processes: [Process("radiology") with { EntryPoint = true }])]));
        await Assert.ThrowsAsync<KaleidoConfigurationException>(() => CreateSut().GetForCallerAsync(false, Cancel));
    }

    [Fact]
    public async Task GetForCaller_TwoVersionsOfOneEntryProcessor_AreOneProcessor()
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("clinic", "1", [Process("clinic") with { EntryPoint = true }]),
            Service("CLINIC", "2", [Process("clinic") with { EntryPoint = true }])]));
        Assert.Equal(2, (await CreateSut().GetForCallerAsync(false, Cancel)).Services.Count);
    }

    [Fact]
    public async Task GetForCaller_CompleteCatalog_ReportsPublishedCountsAtDebug()
    {
        var logger = CreateLogger();

        var registry = await CreateSut(logger.Object).GetForCallerAsync(false, Cancel);

        Assert.False(registry.Snapshot.Partial);
        Assert.Contains(Logs(logger), entry => entry.Level == LogLevel.Debug
            && entry.Message == "Registry response built: 1 process(es), 1 queryable(s).");
    }

    [Fact]
    public async Task GetForCaller_PreservesPartialDiagnosticsAndUnfilteredRevision()
    {
        var missing = new MissingServiceDefinition { Service = new MissingServiceReference { Name = "clinic" }, Reason = "lookup" };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([], new RegistryDiagnostics
        {
            Errors = [new RegistryError { Code = "read", Source = "registry" }],
            MissingServices = [missing],
        }) with
        { Snapshot = new RegistrySnapshot { GeneratedAt = GeneratedAt } });
        var logger = CreateLogger();
        var result = await CreateSut(logger.Object).GetForCallerAsync(false, Cancel);
        Assert.True(result.Snapshot.Partial);
        Assert.Null(result.Snapshot.Revision);
        Assert.Equal(missing, Assert.Single(result.Diagnostics.MissingServices));
        Assert.Contains(Logs(logger), x => x.Level == LogLevel.Warning && x.Message!.Contains("registry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetForCaller_WhenEnforced_InitializesTheCurrentRequestCaller()
    {
        var initializer = new Mock<IKaleidoCorrelationContextInitializer>();
        var services = new ServiceCollection();
        services.AddSingleton(initializer.Object);
        services.AddSingleton(Mock.Of<IKaleidoCorrelationContextAccessor>(x => x.Current == new KaleidoCorrelationContext()));
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }) };
        AllowEverything();
        await CreateSut(accessor: Mock.Of<IHttpContextAccessor>(x => x.HttpContext == context)).GetForCallerAsync(false, Cancel);
        initializer.Verify(x => x.Initialize(It.IsAny<KaleidoCorrelationContext>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetForCaller_AnonymousAuthenticatedAndUnspecified_UseTheCorrectCallerGate(bool authenticated)
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("clinic", processes: [Process("clinic",
            Step("anonymous", new AccessDefinition { Mode = "anonymous" }),
            Step("authenticated", new AccessDefinition { Mode = "authenticated" }),
            Step("unspecified", new AccessDefinition { Mode = "unspecified" }),
            Step("inherited"))])]));
        authorizer.Setup(x => x.IsEnforced).Returns(true);
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), Cancel))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => rule?.AllowAnonymous == true);
        using var services = new ServiceCollection().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([], authenticated ? "test" : null)),
        };
        var result = await CreateSut(accessor: Mock.Of<IHttpContextAccessor>(x => x.HttpContext == context)).GetForCallerAsync(false, Cancel);
        var process = Assert.Single(Assert.Single(result.Services).Processes);
        Assert.Equal(authenticated ? ["anonymous", "authenticated"] : ["anonymous"], process.Steps.Select(x => x.Id));
        Assert.Equal(process.Steps.Select(x => x.Id), process.InitialSteps);
        authorizer.Verify(x => x.CanAccessAsync(It.Is<AuthorizationMetadata>(rule => rule.AllowAnonymous), Cancel), Times.Once);
        authorizer.Verify(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, Cancel), Times.Exactly(2));
    }

    [Theory]
    [InlineData("anonymous")]
    [InlineData("authenticated")]
    [InlineData("unspecified")]
    public async Task GetForCaller_DeclaredModesWithExtraRequirements_FailClosed(string mode)
    {
        var access = new AccessDefinition { Mode = mode, Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["admin"] }] };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("clinic", processes: [Process("clinic", Step("secret", access))])]));
        AllowEverything();
        using var services = new ServiceCollection().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var context = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity([], "test")) };
        Assert.Empty((await CreateSut(accessor: Mock.Of<IHttpContextAccessor>(x => x.HttpContext == context)).GetForCallerAsync(false, Cancel)).Services);
        authorizer.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetForCaller_RestrictedRoleAndPolicy_UsesTheServiceScopedHostRules()
    {
        var role = new AccessRequirement { Type = "role", Match = "any", Values = ["radiology", "staff"] };
        var policy = new AccessRequirement { Type = "policy-reference", Match = "all", Namespace = "CLINIC", Values = ["read-chart"] };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("clinic", processes: [Process("clinic",
            Step("role", new AccessDefinition { Mode = "restricted", Requirements = [role] }),
            Step("policy", new AccessDefinition { Mode = "restricted", Requirements = [policy] }),
            Step("both", new AccessDefinition { Mode = "restricted", Requirements = [role, policy] }))])]));
        authorizer.Setup(x => x.IsEnforced).Returns(true);
        using var services = new ServiceCollection().BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "radiology")], "test")),
        };
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), Cancel))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) =>
                context.User.Identity?.IsAuthenticated == true &&
                (rule?.Roles.Contains("radiology") == true && context.User.IsInRole("radiology") && rule.Policy is null ||
                 rule?.Policy == "read-chart" && rule.Roles.Count == 0));
        var process = Assert.Single(Assert.Single((await CreateSut(accessor: Mock.Of<IHttpContextAccessor>(x => x.HttpContext == context)).GetForCallerAsync(false, Cancel)).Services).Processes);
        Assert.Equal(["role", "policy"], process.Steps.Select(x => x.Id));
        Assert.Equal(["role", "policy"], process.InitialSteps);
        authorizer.Verify(x => x.CanAccessAsync(It.Is<AuthorizationMetadata>(rule =>
            rule.Policy == "read-chart" && rule.Roles.Contains("radiology")), Cancel), Times.Once);
    }

    [Fact]
    public async Task GetForCaller_Lookups_ResolvePinnedVersionsAndWithholdUnavailableViews()
    {
        var publicView = new QueryableViewDefinition { Id = "public", Access = new AccessDefinition { Mode = "anonymous" }, Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } } };
        var privateView = publicView with { Id = "private", Access = Radiology };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("clinic", processes: [Process("clinic", Step("start", inputs: [
                Input("deniedDirect", "member", "profile"),
                Input("allowedView", "member", "profile", "PUBLIC"),
                Input("allowedDirect", "member", "profile", version: "2"),
                Input("deniedView", "member", "profile", "private", "2"),
                Input("unknownView", "member", "profile", "absent"),
                Input("unknownVersion", "member", "profile", version: "3"),
            ]))]),
            Service("member", "1", queryables: [Queryable("profile", Radiology, [publicView])]),
            Service("member", "2", queryables: [Queryable("profile", views: [privateView])]),
        ]));
        AllowEverything();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), Cancel))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => !rule?.Roles.Contains("radiology") == true);
        var result = await CreateSut().GetForCallerAsync(false, Cancel);
        var inputs = Assert.Single(Assert.Single(result.Services[0].Processes).Steps).Inputs;
        Assert.Equal(["deniedDirect", "allowedView", "allowedDirect", "deniedView", "unknownView", "unknownVersion"], inputs.Select(x => x.Id));
        int[] withheld = [0, 3, 4, 5];
        Assert.All(withheld, index =>
        {
            Assert.Null(inputs[index].ValueSource);
            Assert.Equal("pro_not_permitted", inputs[index].Notice?.Code);
            Assert.DoesNotContain("member", inputs[index].Notice?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        });
        int[] permitted = [1, 2];
        Assert.All(permitted, index => Assert.NotNull(inputs[index].ValueSource?.Lookup));
        Assert.Empty(Assert.Single(result.Services[1].Queryables).Bindings);
        Assert.Equal("public", Assert.Single(result.Services[1].Queryables[0].Views).Id);
        Assert.Empty(Assert.Single(result.Services[2].Queryables).Views);
    }

    [Fact]
    public async Task GetForCaller_RoutesFollowOnlyVisibleServiceVersionsAndStepReferences()
    {
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([
            Service("CLINIC", "1", processes: [Process("workflow", Step("Visible") with
            {
                Availability = new StepAvailabilityDefinition { DependsOn = ["Hidden", "visible"], AvailableAfter = ["Hidden", "Visible"], AvailableUntil = ["Hidden"] },
            }, Step("Hidden", Radiology)) with { InitialSteps = ["Visible", "Hidden"] }]),
            Service("clinic", "2", processes: [Process("workflow", Step("Hidden", Radiology))]),
            Service("empty", queryables: [Queryable("hidden", Radiology)]),
        ]));
        AllowEverything();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), Cancel))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => rule?.Roles.Contains("radiology") != true);
        var result = await CreateSut().GetForCallerAsync(false, Cancel);
        Assert.Equal("1", Assert.Single(result.Services).Id.Version);
        var process = Assert.Single(result.Services[0].Processes);
        Assert.Equal(["Visible"], process.InitialSteps);
        var step = Assert.Single(process.Steps);
        Assert.Equal("Visible", step.Id);
        Assert.Equal(["visible"], step.Availability.DependsOn);
        Assert.Equal(["Visible"], step.Availability.AvailableAfter);
        Assert.Empty(step.Availability.AvailableUntil);
        Assert.Equal("1", Assert.Single(result.Routing).Service.Version);
    }

    [Fact]
    public async Task GetForCaller_EnforcedPartialRead_PreservesDiagnosticsButNotHiddenServices()
    {
        var diagnostics = new RegistryDiagnostics
        {
            Errors = [new RegistryError { Code = "offline", Source = "downstream" }],
            MissingServices = [new MissingServiceDefinition { Service = new MissingServiceReference { Name = "missing" }, Reason = "unavailable" }],
        };
        source.Setup(x => x.GetAsync(Cancel)).ReturnsAsync(Registry([Service("secret", processes: [Process("secret", Step("hidden", Radiology))])], diagnostics));
        AllowEverything();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), Cancel)).ReturnsAsync(false);
        var result = await CreateSut().GetForCallerAsync(false, Cancel);
        Assert.True(result.Snapshot.Partial);
        Assert.Equal(diagnostics, result.Diagnostics);
        Assert.Empty(result.Services);
        Assert.Empty(result.Routing);
        Assert.NotEqual("source-r1", result.Snapshot.Revision);
    }

    private static Mock<ILogger<KaleidoRegistryService>> CreateLogger()
    {
        var logger = new Mock<ILogger<KaleidoRegistryService>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        return logger;
    }

    private static (LogLevel Level, string? Message)[] Logs(Mock<ILogger<KaleidoRegistryService>> logger) =>
        logger.Invocations.Where(x => string.Equals(x.Method.Name, "Log", StringComparison.Ordinal))
            .Select(x => ((LogLevel)x.Arguments[0], x.Arguments[2]?.ToString())).ToArray();
}

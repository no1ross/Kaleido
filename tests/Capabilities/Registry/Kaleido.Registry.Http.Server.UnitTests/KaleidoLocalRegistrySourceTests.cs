using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Http;

namespace Kaleido.Registry.Http.Server.UnitTests;

public sealed class KaleidoLocalRegistrySourceTests : SutFixture
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly Mock<IKaleidoLocalRegistrySnapshot> snapshots = new();
    private static readonly TransportRouteDefinition HttpRoute = new() { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/" } };
    private static readonly TransportRouteDefinition GrpcRoute = new() { Transport = "grpc" };

    private KaleidoLocalRegistrySource CreateSut(ServiceDefinition service, params TransportRouteDefinition[] transports)
    {
        snapshots.Setup(x => x.Document()).Returns(new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = time.GetUtcNow(), Revision = "cached-revision" },
            Services = [service],
            Routing = [new RouteDefinition { Service = service.Id, Transports = transports }],
            Diagnostics = new RegistryDiagnostics(),
        });
        return new KaleidoLocalRegistrySource(snapshots.Object);
    }

    [Fact]
    public async Task LocalSnapshot_ContainsOnlyThisVersionAndItsPublishedHttpRoute()
    {
        var query = new BindingDefinition
        {
            Transport = "http",
            Operation = "query",
            Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/members/query" },
        };
        var source = new QueryableDefinition { Id = "Members", Bindings = [query] };
        var service = Service([source]);

        var local = CreateSut(service, HttpRoute);
        var snapshot = await local.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version),
            (snapshot.Contract.Name, snapshot.Contract.Version));
        Assert.Same(service, Assert.Single(snapshot.Services));
        Assert.Same(query, Assert.Single(Assert.Single(snapshot.Services).Queryables.Single().Bindings));
        Assert.Equal("/", Assert.Single(Assert.Single(snapshot.Routing).Transports).Http?.BasePath);
        Assert.Equal("2", Assert.Single(snapshot.Services).Id.Version);
        Assert.NotNull(snapshot.Snapshot.Revision);
        Assert.Equal(time.GetUtcNow(), snapshot.Snapshot.GeneratedAt);
        Assert.Same(snapshot, await local.GetAsync(TestContext.Current.CancellationToken));
        snapshots.Verify(x => x.Document(), Times.Exactly(2));
    }

    [Fact]
    public async Task LocalSnapshot_IncludesInstalledGrpcAlongsideHttpWithoutAnOrigin()
    {
        var source = new QueryableDefinition
        {
            Id = "Members",
            Bindings =
            [
                new BindingDefinition { Transport = "http", Operation = "query", Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/members/query" } },
                new BindingDefinition { Transport = "grpc", Operation = "query", Grpc = new GrpcBindingDefinition { Service = "kaleido.grpc.v1.KaleidoQueryable", Method = "Query" } },
            ],
        };

        var snapshot = await CreateSut(Service([source]), HttpRoute, GrpcRoute).GetAsync(TestContext.Current.CancellationToken);

        var routes = Assert.Single(snapshot.Routing).Transports;
        Assert.Equal(["http", "grpc"], routes.Select(route => route.Transport));
        Assert.Equal("/", routes[0].Http?.BasePath);
        Assert.Null(routes[1].Http);
        Assert.Equal(2, Assert.Single(Assert.Single(snapshot.Services).Queryables).Bindings.Count);
    }

    [Fact]
    public async Task LocalSnapshot_ViewOnlyHttpBindingPublishesTheLocalRoute()
    {
        var view = new QueryableViewDefinition
        {
            Id = "Recent",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
            Bindings = [new BindingDefinition { Transport = "http", Operation = "query", Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/members/recent/query" } }],
        };
        var source = new QueryableDefinition { Id = "Members", Views = [view] };

        var snapshot = await CreateSut(Service([source]), HttpRoute).GetAsync(TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(snapshot.Services).Queryables[0].Bindings);
        Assert.Equal("/", Assert.Single(Assert.Single(snapshot.Routing).Transports).Http?.BasePath);
    }

    [Fact]
    public async Task EmptyLocalCatalog_DoesNotInventCallBindings()
    {
        var snapshot = await CreateSut(Service()).GetAsync(TestContext.Current.CancellationToken);

        var route = Assert.Single(snapshot.Routing);
        Assert.Equal(("member", "2"), (route.Service.Name, route.Service.Version));
        Assert.Empty(route.Transports);
        Assert.Empty(Assert.Single(snapshot.Services).Queryables);
        Assert.Empty(Assert.Single(snapshot.Services).Processes);
        Assert.Empty(snapshot.Diagnostics.MissingServices);
        Assert.False(snapshot.Snapshot.Partial);
    }

    [Fact]
    public async Task CallerView_KeepsAllowedViewWithoutExposingDeniedDirectBinding()
    {
        var binding = new BindingDefinition
        {
            Transport = "http",
            Operation = "query",
            Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/members/query" },
        };
        var view = new QueryableViewDefinition
        {
            Id = "Recent",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
            Access = new AccessDefinition { Mode = "anonymous" },
            Bindings = [binding],
        };
        var source = new QueryableDefinition
        {
            Id = "Members",
            Access = new AccessDefinition
            {
                Mode = "restricted",
                Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["direct"] }],
            },
            Bindings = [binding],
            Views = [view],
        };
        var sut = CreateSut(Service([source]));
        var authorizer = RestrictedAuthorizer();

        var filtered = await sut.GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);

        var queryable = Assert.Single(Assert.Single(filtered.Services).Queryables);
        Assert.Empty(queryable.Bindings);
        Assert.Same(view, Assert.Single(queryable.Views));
        Assert.NotEqual((await sut.GetAsync(TestContext.Current.CancellationToken)).Snapshot.Revision, filtered.Snapshot.Revision);
    }

    [Fact]
    public async Task CallerView_PrunesHiddenStepReferencesAndWithholdsRemoteLookups()
    {
        var lookup = new ValueDefinition
        {
            Id = "memberId",
            Presence = new PresenceDefinition { Required = true, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
            ValueSource = new ValueSourceDefinition
            {
                Kind = "lookup",
                Lookup = new LookupSourceDefinition
                {
                    Service = new ServiceReference { Name = "remote", Version = "1" },
                    Queryable = "Members",
                    ValueField = "id",
                    Group = "member",
                },
            },
        };
        var hidden = new StepDefinition
        {
            Id = "Hidden",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Access = new AccessDefinition
            {
                Mode = "restricted",
                Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["private"] }],
            },
        };
        var visible = new StepDefinition
        {
            Id = "Visible",
            Availability = new StepAvailabilityDefinition { DependsOn = ["Hidden"] },
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Access = new AccessDefinition { Mode = "anonymous" },
            Inputs = [lookup],
        };
        var service = Service() with
        {
            Processes = [new ProcessDefinition { Id = "Workflow", InitialSteps = ["Hidden"], Steps = [hidden, visible] }],
        };
        var sut = CreateSut(service);

        var filtered = await sut.GetForCallerAsync(RestrictedAuthorizer().Object, Caller("alice"), TestContext.Current.CancellationToken);

        var process = Assert.Single(Assert.Single(filtered.Services).Processes);
        Assert.Empty(process.InitialSteps);
        var step = Assert.Single(process.Steps);
        Assert.Empty(step.Availability.DependsOn);
        var input = Assert.Single(step.Inputs);
        Assert.Null(input.ValueSource);
        Assert.Equal("pro_not_permitted", input.Notice?.Code);
        Assert.Same(lookup.ValueSource, Assert.Single(visible.Inputs).ValueSource);
    }

    [Fact]
    public async Task CallerView_RevisionIsStableForOneSubjectAndDifferentAcrossSubjects()
    {
        var source = new QueryableDefinition { Id = "Members", Access = new AccessDefinition { Mode = "anonymous" } };
        var sut = CreateSut(Service([source]));
        var authorizer = RestrictedAuthorizer();

        var first = await sut.GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);
        var repeated = await sut.GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);
        var other = await sut.GetForCallerAsync(authorizer.Object, Caller("bob"), TestContext.Current.CancellationToken);

        Assert.Equal(first.Snapshot.Revision, repeated.Snapshot.Revision);
        Assert.NotEqual(first.Snapshot.Revision, other.Snapshot.Revision);
    }

    [Fact]
    public async Task CallerView_UnenforcedReturnsUnmodifiedSnapshot_WhileDeniedCapabilitiesRemoveServiceAndRoute()
    {
        var source = new QueryableDefinition { Id = "Members", Access = new AccessDefinition { Mode = "authenticated" } };
        var sut = CreateSut(Service([source]));
        var full = await sut.GetAsync(TestContext.Current.CancellationToken);
        var authorizer = RestrictedAuthorizer();
        authorizer.SetupGet(x => x.IsEnforced).Returns(false);

        Assert.Same(full, await sut.GetForCallerAsync(authorizer.Object, new DefaultHttpContext(), TestContext.Current.CancellationToken));
        authorizer.SetupGet(x => x.IsEnforced).Returns(true);
        var denied = await sut.GetForCallerAsync(authorizer.Object, new DefaultHttpContext(), TestContext.Current.CancellationToken);
        Assert.Empty(denied.Services);
        Assert.Empty(denied.Routing);
        Assert.Same(source, Assert.Single(full.Services).Queryables.Single());
        authorizer.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CallerView_KeepsOnlyPermittedStepsAndViews_AndPrunesEveryStepReference()
    {
        var denied = new AccessDefinition { Mode = "restricted", Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["staff"] }] };
        var open = new AccessDefinition { Mode = "anonymous" };
        var binding = new BindingDefinition { Transport = "http", Operation = "query" };
        var permittedView = new QueryableViewDefinition { Id = "Allowed", Access = open, Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } }, Bindings = [binding] };
        var hiddenView = permittedView with { Id = "Denied", Access = denied };
        var direct = new QueryableDefinition { Id = "Direct", Access = open, Bindings = [binding], Views = [hiddenView] };
        var viewsOnly = new QueryableDefinition { Id = "ViewsOnly", Access = denied, Bindings = [binding], Views = [permittedView, hiddenView] };
        var omitted = new QueryableDefinition { Id = "Omitted", Access = denied, Views = [hiddenView] };
        var hidden = Step("Hidden", denied);
        var kept = Step("Kept", open) with
        {
            Availability = new StepAvailabilityDefinition
            {
                DependsOn = ["Hidden", "Kept"],
                AvailableAfter = ["HIDDEN", "Kept"],
                AvailableUntil = ["Hidden", "Kept"],
            },
        };
        var service = Service([direct, viewsOnly, omitted]) with
        {
            Processes =
            [
                new ProcessDefinition { Id = "Mixed", InitialSteps = ["Hidden", "KEPT"], Steps = [hidden, kept] },
                new ProcessDefinition { Id = "Invisible", Steps = [hidden] },
                new ProcessDefinition { Id = "NoSteps" },
            ],
        };

        var result = await CreateSut(service).GetForCallerAsync(RestrictedAuthorizer().Object, Caller("alice"), TestContext.Current.CancellationToken);
        var published = Assert.Single(result.Services);
        Assert.Equal(["Direct", "ViewsOnly"], published.Queryables.Select(queryable => queryable.Id));
        Assert.Same(binding, Assert.Single(published.Queryables[0].Bindings));
        Assert.Empty(published.Queryables[0].Views);
        Assert.Empty(published.Queryables[1].Bindings);
        Assert.Same(permittedView, Assert.Single(published.Queryables[1].Views));
        Assert.Equal(["Mixed", "NoSteps"], published.Processes.Select(process => process.Id));
        var process = published.Processes[0];
        Assert.Equal("KEPT", Assert.Single(process.InitialSteps));
        var step = Assert.Single(process.Steps);
        Assert.Equal("Kept", step.Id);
        Assert.Equal(["Kept"], step.Availability.DependsOn);
        Assert.Equal(["Kept"], step.Availability.AvailableAfter);
        Assert.Equal(["Kept"], step.Availability.AvailableUntil);
        Assert.Empty(published.Processes[1].Steps);
        Assert.Single(result.Routing);
    }

    [Fact]
    public async Task CallerView_PreservesOnlyCallerPermittedLocalLookups_WithoutAlteringPlainInputs()
    {
        var open = new AccessDefinition { Mode = "anonymous" };
        var denied = new AccessDefinition { Mode = "restricted", Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["staff"] }] };
        var view = new QueryableViewDefinition { Id = "Recent", Access = open, Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } } };
        var queryable = new QueryableDefinition { Id = "Members", Access = denied, Bindings = [new BindingDefinition { Transport = "http", Operation = "query" }], Views = [view] };
        var plain = Input("plain");
        var service = Service([queryable]) with
        {
            Processes = [new ProcessDefinition { Id = "Workflow", Steps = [Step("Start", open) with
            {
                Inputs = [plain, Lookup("allowed-view", "MEMBERS", "recent"), Lookup("denied-direct", "members"),
                    Lookup("unknown-view", "members", "Unknown"), Lookup("other-version", "Members", "Recent", "3"),
                    Lookup("other-service", "Members", "Recent", "2", "remote")],
            }] }],
        };
        var sut = CreateSut(service);
        var full = await sut.GetAsync(TestContext.Current.CancellationToken);
        var filtered = await sut.GetForCallerAsync(RestrictedAuthorizer().Object, Caller("alice"), TestContext.Current.CancellationToken);
        var inputs = Assert.Single(Assert.Single(filtered.Services).Processes).Steps.Single().Inputs;
        Assert.Same(plain, inputs[0]);
        Assert.NotNull(inputs[1].ValueSource);
        Assert.Null(inputs[1].Notice);
        foreach (var input in inputs.Skip(2))
        {
            Assert.Null(input.ValueSource);
            Assert.Equal("pro_not_permitted", input.Notice?.Code);
        }

        Assert.All(Assert.Single(Assert.Single(full.Services).Processes).Steps.Single().Inputs.Skip(1), input => Assert.NotNull(input.ValueSource));
    }

    [Fact]
    public async Task CallerView_AuthenticatedWithoutStableSubjectChangesRevision_WhileAnonymousIsStable()
    {
        var sut = CreateSut(Service([new QueryableDefinition { Id = "Members", Access = new AccessDefinition { Mode = "anonymous" } }]));
        var authorizer = RestrictedAuthorizer();
        var noSubject = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([], "test")) };
        var first = await sut.GetForCallerAsync(authorizer.Object, noSubject, TestContext.Current.CancellationToken);
        var second = await sut.GetForCallerAsync(authorizer.Object, noSubject, TestContext.Current.CancellationToken);
        Assert.NotEqual(first.Snapshot.Revision, second.Snapshot.Revision);
        var named = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], "test")) };
        var namedResult = await sut.GetForCallerAsync(authorizer.Object, named, TestContext.Current.CancellationToken);
        Assert.Equal(namedResult.Snapshot.Revision, (await sut.GetForCallerAsync(authorizer.Object, named, TestContext.Current.CancellationToken)).Snapshot.Revision);
        var anonymous = new DefaultHttpContext();
        Assert.Equal((await sut.GetForCallerAsync(authorizer.Object, anonymous, TestContext.Current.CancellationToken)).Snapshot.Revision,
            (await sut.GetForCallerAsync(authorizer.Object, anonymous, TestContext.Current.CancellationToken)).Snapshot.Revision);
    }

    [Theory]
    [InlineData("unspecified", false)]
    [InlineData("authenticated", true)]
    [InlineData("anonymous", true)]
    [InlineData("restricted", false)]
    [InlineData("unexpected", false)]
    public async Task CallerView_AccessModesFailClosedUnlessAllowed(string mode, bool expected)
    {
        var queryable = new QueryableDefinition { Id = "Members", Access = new AccessDefinition { Mode = mode } };
        var result = await CreateSut(Service([queryable])).GetForCallerAsync(RestrictedAuthorizer().Object, Caller("alice"), TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Services.Count == 1);
    }

    [Fact]
    public async Task CallerView_RestrictedPolicyAndRoleArePassedTogether_UnknownShapesAreDenied()
    {
        var allowed = new AccessDefinition
        {
            Mode = "restricted",
            Requirements =
        [
            new AccessRequirement { Type = "role", Match = "any", Values = ["staff", "admin"] },
            new AccessRequirement { Type = "policy-reference", Match = "all", Namespace = "MEMBER", Values = ["known"] },
        ]
        };
        var invalid = new AccessDefinition
        {
            Mode = "restricted",
            Requirements =
            [new AccessRequirement { Type = "policy-reference", Match = "all", Namespace = "remote", Values = ["known"] }]
        };
        var authorizer = RestrictedAuthorizer();
        authorizer.Setup(x => x.CanAccessAsync(It.Is<AuthorizationMetadata?>(rule => rule != null && rule.Policy == "known" && rule.Roles.Count == 2), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var service = Service([new QueryableDefinition { Id = "Known", Access = allowed }, new QueryableDefinition { Id = "Foreign", Access = invalid },
            new QueryableDefinition { Id = "Unknown", Access = new AccessDefinition { Mode = "restricted", Requirements =
                [new AccessRequirement { Type = "unrecognized", Match = "all", Values = ["known"] }] } }]);
        var result = await CreateSut(service).GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);
        Assert.Equal("Known", Assert.Single(Assert.Single(result.Services).Queryables).Id);
        authorizer.Verify(x => x.CanAccessAsync(It.Is<AuthorizationMetadata?>(rule => rule != null && rule.Policy == "known" && rule.Roles.Count == 2), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CallerView_AuthenticatedAccessRequiresHostAuthentication_AndUnspecifiedUsesAuthorizer()
    {
        var service = Service([
            new QueryableDefinition { Id = "SignedIn", Access = new AccessDefinition { Mode = "authenticated" } },
            new QueryableDefinition { Id = "Unspecified" },
            new QueryableDefinition { Id = "Public", Access = new AccessDefinition { Mode = "anonymous" } },
        ]);
        var authorizer = RestrictedAuthorizer();
        var anonymous = await CreateSut(service).GetForCallerAsync(authorizer.Object, new DefaultHttpContext(), TestContext.Current.CancellationToken);
        Assert.Equal("Public", Assert.Single(Assert.Single(anonymous.Services).Queryables).Id);
        authorizer.Verify(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, It.IsAny<CancellationToken>()), Times.Once);

        var signedIn = await CreateSut(service).GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);
        Assert.Equal(["SignedIn", "Public"], Assert.Single(signedIn.Services).Queryables.Select(queryable => queryable.Id));
    }

    [Fact]
    public async Task CallerView_AnonymousClaimCannotImpersonateSubject_AndIssuerSeparatesAuthenticatedSubjects()
    {
        var sut = CreateSut(Service([new QueryableDefinition { Id = "Public", Access = new AccessDefinition { Mode = "anonymous" } }]));
        var authorizer = RestrictedAuthorizer();
        var anonymous = new DefaultHttpContext();
        var spoofed = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")])) };
        var first = await sut.GetForCallerAsync(authorizer.Object, anonymous, TestContext.Current.CancellationToken);
        var spoofedResult = await sut.GetForCallerAsync(authorizer.Object, spoofed, TestContext.Current.CancellationToken);
        Assert.Equal(first.Snapshot.Revision, spoofedResult.Snapshot.Revision);

        var issuerA = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice", ClaimValueTypes.String, "issuer-a")], "test")) };
        var issuerB = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice", ClaimValueTypes.String, "issuer-b")], "test")) };
        var a = await sut.GetForCallerAsync(authorizer.Object, issuerA, TestContext.Current.CancellationToken);
        var b = await sut.GetForCallerAsync(authorizer.Object, issuerB, TestContext.Current.CancellationToken);
        Assert.NotEqual(a.Snapshot.Revision, b.Snapshot.Revision);
        Assert.NotEqual(first.Snapshot.Revision, a.Snapshot.Revision);
    }

    [Theory]
    [InlineData("role", "all", "member", 2)]
    [InlineData("role", "unknown", "member", 1)]
    [InlineData("policy-reference", "any", "member", 1)]
    [InlineData("policy-reference", "all", "other", 1)]
    [InlineData("policy-reference", "all", "member", 2)]
    public async Task CallerView_UnsupportedRestrictedRequirementsNeverBecomeGrants(string type, string match, string scope, int valueCount)
    {
        var values = valueCount == 2 ? new[] { "first", "second" } : ["first"];
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements = [new AccessRequirement { Type = type, Match = match, Namespace = scope, Values = values }],
        };
        var authorizer = RestrictedAuthorizer();
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var result = await CreateSut(Service([new QueryableDefinition { Id = "Secret", Access = access }]))
            .GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);
        Assert.Empty(result.Services);
        Assert.Empty(result.Routing);
        authorizer.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LocalSnapshot_UsesTheSeparateRouteSourceWithoutInferringAProtocol()
    {
        var http = new BindingDefinition { Transport = "HTTP", Operation = "execute" };
        var nonHttp = new BindingDefinition { Transport = "grpc", Operation = "execute" };
        var process = new ProcessDefinition { Id = "Workflow", Bindings = [nonHttp], Steps = [Step("Start", new AccessDefinition { Mode = "anonymous" }) with { Bindings = [http] }] };
        var view = new QueryableViewDefinition { Id = "Recent", Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } }, Bindings = [http] };
        var service = Service([new QueryableDefinition { Id = "Members", Bindings = [nonHttp], Views = [view] }]) with { Processes = [process] };
        var sut = CreateSut(service, HttpRoute);
        var snapshot = await sut.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal("/", Assert.Single(Assert.Single(snapshot.Routing).Transports).Http?.BasePath);
        Assert.Same(process, Assert.Single(Assert.Single(snapshot.Services).Processes));
        Assert.Same(view, Assert.Single(Assert.Single(snapshot.Services).Queryables.Single().Views));

        var processOnly = await CreateSut(Service() with { Processes = [process with { Steps = [], Bindings = [http] }] }, HttpRoute)
            .GetAsync(TestContext.Current.CancellationToken);
        Assert.Single(Assert.Single(processOnly.Routing).Transports);
        var nonHttpOnly = await CreateSut(Service([new QueryableDefinition { Id = "Members", Bindings = [nonHttp] }]))
            .GetAsync(TestContext.Current.CancellationToken);
        Assert.Empty(Assert.Single(nonHttpOnly.Routing).Transports);
    }

    [Fact]
    public async Task CallerView_RestrictedRequirementsKeepDeclaredRoleAndLocalPolicyNames()
    {
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements =
            [
                new AccessRequirement { Type = "role", Match = "all", Values = ["Staff"] },
                new AccessRequirement { Type = "policy-reference", Match = "all", Namespace = "MEMBER", Values = ["CanRead"] },
            ],
        };
        var authorizer = RestrictedAuthorizer();
        authorizer.Setup(x => x.CanAccessAsync(It.Is<AuthorizationMetadata?>(rule => rule != null &&
            rule.Policy == "CanRead" && rule.Roles.Count == 1 && rule.Roles[0] == "Staff"), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var result = await CreateSut(Service([new QueryableDefinition { Id = "Members", Access = access }]))
            .GetForCallerAsync(authorizer.Object, Caller("alice"), TestContext.Current.CancellationToken);
        Assert.Equal("Members", Assert.Single(Assert.Single(result.Services).Queryables).Id);
    }

    private static StepDefinition Step(string id, AccessDefinition access) => new()
    {
        Id = id,
        Access = access,
        Availability = new StepAvailabilityDefinition(),
        Behavior = new StepBehaviorDefinition { Purpose = "operation" },
    };

    private static ValueDefinition Input(string id) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = false, Nullable = false },
        Schema = new ValueSchema { Type = "string" },
    };

    private static ValueDefinition Lookup(string id, string queryable, string? view = null, string version = "2", string service = "member") =>
        Input(id) with
        {
            ValueSource = new ValueSourceDefinition
            {
                Kind = "lookup",
                Lookup = new LookupSourceDefinition
                {
                    Service = new ServiceReference { Name = service, Version = version },
                    Queryable = queryable,
                    View = view,
                    ValueField = "id",
                    Group = "member",
                }
            }
        };

    private static Mock<IKaleidoAuthorizer> RestrictedAuthorizer()
    {
        var authorizer = new Mock<IKaleidoAuthorizer>();
        authorizer.SetupGet(x => x.IsEnforced).Returns(true);
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationMetadata? rule, CancellationToken _) => rule?.AllowAnonymous == true);
        return authorizer;
    }

    private static DefaultHttpContext Caller(string subject) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], "test")),
    };

    private static ServiceDefinition Service(IReadOnlyList<QueryableDefinition>? queryables = null) => new()
    {
        Id = new ServiceReference { Name = "member", Version = "2" },
        Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        Queryables = queryables ?? [],
    };
}

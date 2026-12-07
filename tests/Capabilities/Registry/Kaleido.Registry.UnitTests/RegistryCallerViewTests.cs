using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.UnitTests;

public sealed class RegistryCallerViewTests : Kaleido.UnitTests.SutFixture
{
    private readonly Mock<IRegistryCallerAccessEvaluator> evaluator = new();

    private static RegistryCallerView CreateSut() => new();

    private static RegistryDocument Document(params ServiceDefinition[] services) => new()
    {
        Contract = new RegistryContractDescriptor { Name = "kaleido-registry", Version = "1.0" },
        Snapshot = new RegistrySnapshot { GeneratedAt = new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero), Revision = "full" },
        Services = services,
        Routing = [.. services.Select(service => new RouteDefinition { Service = service.Id })],
        Diagnostics = new RegistryDiagnostics(),
    };

    private static ServiceDefinition Service(string name, IReadOnlyList<ProcessDefinition>? processes = null, IReadOnlyList<QueryableDefinition>? queryables = null) => new()
    {
        Id = new ServiceReference { Name = name, Version = "1" },
        Availability = new AvailabilityDefinition { Status = "available" },
        Processes = processes ?? [],
        Queryables = queryables ?? [],
    };

    private static ValueDefinition Lookup(string service, string source = "members", string version = "1") => new()
    {
        Id = "id",
        Presence = new PresenceDefinition { Required = true, Nullable = false },
        Schema = new ValueSchema { Type = "string" },
        ValueSource = new ValueSourceDefinition
        {
            Kind = "lookup",
            Lookup = new LookupSourceDefinition
            {
                Service = new ServiceReference { Name = service, Version = version },
                Queryable = source,
                ValueField = "id",
                Group = "id",
            },
        },
    };

    private static ClaimsPrincipal Caller(string subject) =>
        new(new ClaimsIdentity([new Claim("sub", subject)], "test"));

    [Fact]
    public async Task ForCaller_WhenNotEnforced_ReturnsFullSnapshotWithoutCallingAuthorizer()
    {
        var full = Document(Service("member", queryables: [new QueryableDefinition { Id = "members" }]));
        Assert.Same(full, await CreateSut().ForCallerAsync(full, Caller("a"), evaluator.Object, false, TestContext.Current.CancellationToken));
        evaluator.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ForCaller_UsesFullCentralLookupButOnlyFilteredLocalQueryables(bool local, bool redacted)
    {
        evaluator.SetupGet(x => x.IsEnforced).Returns(true);
        evaluator.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var step = new StepDefinition
        {
            Id = "start",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Inputs = [Lookup("member")],
        };
        var full = Document(Service("clinic", [new ProcessDefinition { Id = "clinic", Steps = [step] }]),
            Service("member", queryables: [new QueryableDefinition { Id = "members", Bindings = [new BindingDefinition { Transport = "http", Operation = "query" }] }]));
        var result = await CreateSut().ForCallerAsync(full, Caller("alice"), evaluator.Object, local, TestContext.Current.CancellationToken);
        var input = Assert.Single(Assert.Single(Assert.Single(result.Services[0].Processes).Steps).Inputs);
        Assert.Equal(redacted, input.ValueSource is null);
        Assert.Equal(redacted ? "pro_not_permitted" : null, input.Notice?.Code);
        Assert.NotNull(Assert.Single(step.Inputs).ValueSource);
    }

    [Theory]
    [InlineData("MEMBER", "membersource", "1", false)]
    [InlineData("member", "membersource", "2", false)]
    [InlineData("MEMBER", "membersource", "3", true)]
    [InlineData("nowhere", "GhostSource", "1", true)]
    public async Task ForCaller_CentralLookupsRespectCaseAndPinnedServiceVersion(
        string lookupService, string lookupSource, string version, bool redacted)
    {
        evaluator.SetupGet(x => x.IsEnforced).Returns(true);
        evaluator.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var step = new StepDefinition
        {
            Id = "start",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Inputs = [Lookup(lookupService, lookupSource, version)],
        };
        var member = Service("member", queryables: [new QueryableDefinition
        {
            Id = "MemberSource",
            Bindings = [new BindingDefinition { Transport = "grpc", Operation = "query" }],
        }]);
        var full = Document(Service("clinic", [new ProcessDefinition { Id = "clinic", Steps = [step] }]),
            member, member with { Id = member.Id with { Version = "2" } });

        var filtered = await CreateSut().ForCallerAsync(full, Caller("alice"), evaluator.Object,
            local: false, TestContext.Current.CancellationToken);
        var input = Assert.Single(Assert.Single(Assert.Single(filtered.Services[0].Processes).Steps).Inputs);

        Assert.Equal(redacted, input.ValueSource is null);
        Assert.Equal(redacted ? "pro_not_permitted" : null, input.Notice?.Code);
    }

    [Fact]
    public async Task ForCaller_MissingSnapshotIsRejectedBeforeFiltering()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateSut().ForCallerAsync(null!, Caller("alice"),
            evaluator.Object, local: false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ForCaller_WhenCanceledStopsBeforeEvaluatingAccess()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().ForCallerAsync(Document(Service("member")),
            Caller("alice"), evaluator.Object, local: false, canceled.Token));
        evaluator.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ForCaller_UnknownAccessFailsClosedAndRevisionIsCallerScoped()
    {
        evaluator.SetupGet(x => x.IsEnforced).Returns(true);
        var full = Document(Service("member", queryables: [new QueryableDefinition
        {
            Id = "members", Access = new AccessDefinition { Mode = "unexpected" },
        }]));
        var sut = CreateSut();
        var alice = await sut.ForCallerAsync(full, Caller("alice"), evaluator.Object, false, TestContext.Current.CancellationToken);
        var again = await sut.ForCallerAsync(full, Caller("alice"), evaluator.Object, false, TestContext.Current.CancellationToken);
        var bob = await sut.ForCallerAsync(full, Caller("bob"), evaluator.Object, false, TestContext.Current.CancellationToken);
        Assert.Empty(alice.Services);
        Assert.Empty(alice.Routing);
        Assert.Equal(alice.Snapshot.Revision, again.Snapshot.Revision);
        Assert.NotEqual(alice.Snapshot.Revision, bob.Snapshot.Revision);
        evaluator.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }
}

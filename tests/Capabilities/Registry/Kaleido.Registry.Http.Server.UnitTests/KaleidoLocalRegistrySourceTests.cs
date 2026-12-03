using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Http;

namespace Kaleido.Registry.Http.Server.UnitTests;

public sealed class KaleidoLocalRegistrySourceTests : SutFixture
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly Mock<IRegistryV1DefinitionSource> definitions = new();

    private KaleidoLocalRegistrySource CreateSut(ServiceDefinition service)
    {
        definitions.Setup(x => x.Service()).Returns(service);
        return new KaleidoLocalRegistrySource(definitions.Object, time);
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

        var local = CreateSut(service);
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
        definitions.Verify(x => x.Service(), Times.Once);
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

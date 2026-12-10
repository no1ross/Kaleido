using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc.Server.Authorization;
using Kaleido.Registry;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcAccessTests : SutFixture
{
    private readonly Mock<IKaleidoGrpcAuthorizer> authorization = new();
    private readonly Mock<IProcessV1Definitions> definitions = new();

    public ProcessGrpcAccessTests() => definitions.Setup(x => x.Process()).Returns(new ProcessDefinition { Id = "clinic" });

    private ProcessGrpcAccess CreateSut(bool includeFrameworkMessages = false) => new(definitions.Object,
        new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        new KaleidoProcessGrpcOptions { IncludeFrameworkMessages = includeFrameworkMessages }, authorization.Object);

    [Fact]
    public async Task ForCallerAsync_FailsClosedOnAnUnknownStoredContinuation()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        var result = new ProcessResult
        {
            ProcessId = Guid.Parse("d49eb6aa-6a8a-4916-adb3-802616fdd089"),
            State = ProcessExecutionState.AwaitingRequiredStep,
            RequiredStep = "missing",
            AvailableSteps = ["missing"],
        };

        authorization.SetupGet(x => x.IsEnforced).Returns(true);
        var failure = await Assert.ThrowsAsync<KaleidoFrameworkException>(() => CreateSut()
            .ForCallerAsync(result, caller, TestContext.Current.CancellationToken));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, failure.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IsEnforced_ReflectsTheHostAuthorizationMode(bool enforced)
    {
        authorization.SetupGet(x => x.IsEnforced).Returns(enforced);

        Assert.Equal(enforced, CreateSut().IsEnforced);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForCallerAsync_RedactsFrameworkDiagnosticsUnlessTheHostOptedIn(bool includeFrameworkMessages)
    {
        var diagnostic = new StepProcessingMessage { Type = MessageType.Warning, Code = "trace", Message = "Framework detail." };
        var result = new ProcessResult
        {
            ProcessId = Guid.NewGuid(),
            State = ProcessExecutionState.Active,
            Steps = [new ProcessStepResult
            {
                StepName = "start", CandidateStatus = StepCandidateStatus.Built, IncludedInExecutionPlan = true,
                RuntimeMessages = [diagnostic],
            }],
        };

        var visible = await CreateSut(includeFrameworkMessages).ForCallerAsync(result, new ClaimsPrincipal(),
            TestContext.Current.CancellationToken);

        Assert.Equal(includeFrameworkMessages, Assert.Single(visible.Steps).RuntimeMessages.Count == 1);
        if (includeFrameworkMessages)
        {
            Assert.Same(diagnostic, Assert.Single(Assert.Single(visible.Steps).RuntimeMessages));
        }
    }

    [Fact]
    public async Task AuthorizeStepsAsync_RequiresHostAccessEvenWhenNoStepsAreSubmitted()
    {
        var caller = new ClaimsPrincipal();
        authorization.Setup(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, caller, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var failure = await Assert.ThrowsAsync<KaleidoAuthorizationException>(() => CreateSut()
            .AuthorizeStepsAsync([], caller, TestContext.Current.CancellationToken));

        Assert.False(failure.CallerIsAuthenticated);
        authorization.Verify(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, caller,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AuthorizeStepsAsync_RejectsAnUnpublishedStepForAnAuthenticatedCaller()
    {
        var caller = Caller("alice");
        authorization.Setup(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, caller, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var failure = await Assert.ThrowsAsync<KaleidoAuthorizationException>(() => CreateSut().AuthorizeStepsAsync(
            ["missing"], caller, TestContext.Current.CancellationToken));

        Assert.True(failure.CallerIsAuthenticated);
        definitions.Verify(x => x.Find("missing"), Times.Once);
    }

    private static ClaimsPrincipal Caller(string name) => new(new ClaimsIdentity([new Claim("sub", name)], "test"));

    [Fact]
    public async Task ForCallerAsync_HidesInaccessibleRequiredAndAvailableSteps()
    {
        definitions.Setup(x => x.Find("private")).Returns(new StepDefinition
        {
            Id = "private",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
        });
        authorization.SetupGet(x => x.IsEnforced).Returns(true);
        authorization.Setup(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var sut = CreateSut();
        var snapshot = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            RequiredStep = "private",
            AvailableSteps = ["private"],
        };

        var visible = await sut.ForCallerAsync(snapshot, new ClaimsPrincipal(), TestContext.Current.CancellationToken);

        Assert.Null(visible.RequiredStep);
        Assert.Empty(visible.AvailableSteps);
        Assert.Equal(ProcessorErrorCodes.NotPermitted, visible.Notice?.Code);
    }

    [Fact]
    public async Task ForCallerAsync_PreservesOnlyAuthorizedContinuationsInTheirOriginalOrder()
    {
        definitions.Setup(x => x.Find("public")).Returns(new StepDefinition
        {
            Id = "public",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Access = new AccessDefinition { Mode = "anonymous" },
        });
        definitions.Setup(x => x.Find("private")).Returns(new StepDefinition
        {
            Id = "private",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
        });
        authorization.SetupGet(x => x.IsEnforced).Returns(true);
        authorization.Setup(x => x.CanAccessAsync(It.Is<AuthorizationMetadata>(metadata => metadata.AllowAnonymous),
            It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var snapshot = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            RequiredStep = "private",
            AvailableSteps = ["public", "private"],
        };

        var visible = await CreateSut().ForCallerAsync(snapshot, new ClaimsPrincipal(), TestContext.Current.CancellationToken);

        Assert.Null(visible.RequiredStep);
        Assert.Equal(["public"], visible.AvailableSteps);
        Assert.Equal(ProcessorErrorCodes.NotPermitted, visible.Notice?.Code);
    }

    [Fact]
    public async Task ForCallerAsync_HidesNeverRunDeniedAndExpiredStepsButRetainsAttemptedHistory()
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var open = new AccessDefinition { Mode = "anonymous" };
        static StepDefinition Step(string id, AccessDefinition? access = null, IReadOnlyList<string>? until = null) => new()
        {
            Id = id,
            Access = access,
            Availability = new StepAvailabilityDefinition { AvailableUntil = until ?? [] },
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
        };
        definitions.Setup(x => x.Process()).Returns(new ProcessDefinition
        {
            Id = "clinic",
            Steps = [Step("Admin"), Step("Clerk", open), Step("Expired", open, ["Cutoff"]),
                Step("Cutoff", open), Step("FormerAdmin")],
        });
        authorization.SetupGet(x => x.IsEnforced).Returns(true);
        authorization.Setup(x => x.CanAccessAsync(It.Is<AuthorizationMetadata>(metadata => metadata.AllowAnonymous),
            It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var snapshot = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            Steps = [new ProcessStateStep { StepName = "Admin", Status = StepExecutionStatus.Pending },
                new ProcessStateStep { StepName = "Clerk", Status = StepExecutionStatus.Pending },
                new ProcessStateStep { StepName = "Expired", Status = StepExecutionStatus.Pending },
                new ProcessStateStep { StepName = "Cutoff", Status = StepExecutionStatus.Completed, FirstExecuted = now },
                new ProcessStateStep { StepName = "FormerAdmin", Status = StepExecutionStatus.ValidationFailed, FirstExecuted = now }],
        };

        var visible = await CreateSut().ForCallerAsync(snapshot, Caller("alice"), TestContext.Current.CancellationToken);

        Assert.Equal(["Clerk", "Cutoff", "FormerAdmin"], visible.Steps.Select(step => step.StepName));
        Assert.Equal(5, snapshot.Steps.Count);
    }

    [Fact]
    public async Task ForCallerAsync_ClosesNeverRunStepAfterCutoffWithoutEnforcedAuthorization()
    {
        definitions.Setup(x => x.Process()).Returns(new ProcessDefinition
        {
            Id = "clinic",
            Steps = [new StepDefinition
            {
                Id = "Expired",
                Availability = new StepAvailabilityDefinition { AvailableUntil = ["Cutoff"] },
                Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            }],
        });
        var snapshot = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            Steps = [new ProcessStateStep { StepName = "Cutoff", Status = StepExecutionStatus.Completed,
                FirstExecuted = DateTimeOffset.UnixEpoch },
                new ProcessStateStep { StepName = "Expired", Status = StepExecutionStatus.Pending }],
        };

        var visible = await CreateSut().ForCallerAsync(snapshot, new ClaimsPrincipal(), TestContext.Current.CancellationToken);

        Assert.Equal(["Cutoff"], visible.Steps.Select(step => step.StepName));
        authorization.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<ClaimsPrincipal>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AuthorizeStateAsync_UsesTheSameSharedHostGateAsDiscovery()
    {
        var anonymous = new ClaimsPrincipal();
        var authenticated = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        authorization.Setup(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, anonymous, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        authorization.Setup(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, authenticated, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var sut = CreateSut();

        await Assert.ThrowsAsync<KaleidoAuthorizationException>(() => sut.AuthorizeStateAsync(
            anonymous, TestContext.Current.CancellationToken));
        await sut.AuthorizeStateAsync(authenticated, TestContext.Current.CancellationToken);
        authorization.Verify(x => x.CanAccessAsync(AuthorizationMetadata.Unspecified, authenticated,
            It.IsAny<CancellationToken>()), Times.Once);
    }
}

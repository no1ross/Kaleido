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

    private ProcessGrpcAccess CreateSut() => new(definitions.Object,
        new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        new KaleidoProcessGrpcOptions(), authorization.Object);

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

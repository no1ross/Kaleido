using System.Security.Claims;
using Kaleido.Exceptions;
using Kaleido.Grpc.Server.Authorization;
using Kaleido.Registry;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcAccessTests : SutFixture
{
    private readonly Mock<IKaleidoGrpcAuthorizer> authorization = new();

    private ProcessGrpcAccess CreateSut() => new(Mock.Of<IProcessV1Definitions>(),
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

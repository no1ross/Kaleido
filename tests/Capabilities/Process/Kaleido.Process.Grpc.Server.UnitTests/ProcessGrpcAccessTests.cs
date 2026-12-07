using System.Security.Claims;
using Kaleido.Exceptions;
using Microsoft.AspNetCore.Authorization;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcAccessTests : SutFixture
{
    private static ProcessGrpcAccess CreateSut(KaleidoAuthorizationMode mode) => new(
        Mock.Of<IProcessV1Definitions>(), new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" },
        new KaleidoServerOptions { AuthorizationMode = mode }, new KaleidoProcessGrpcOptions(),
        Mock.Of<IAuthorizationService>());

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

        var failure = await Assert.ThrowsAsync<KaleidoFrameworkException>(() => CreateSut(KaleidoAuthorizationMode.Authenticated)
            .ForCallerAsync(result, caller, TestContext.Current.CancellationToken));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, failure.Code);
    }

    [Fact]
    public async Task AuthorizeStateAsync_RequiresAuthenticationUnlessTheHostDisablesEnforcement()
    {
        var anonymous = new ClaimsPrincipal();
        var authenticated = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        var token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<KaleidoAuthorizationException>(() => CreateSut(KaleidoAuthorizationMode.Authenticated)
            .AuthorizeStateAsync(anonymous, token));
        await CreateSut(KaleidoAuthorizationMode.Authenticated).AuthorizeStateAsync(authenticated, token);
        await CreateSut(KaleidoAuthorizationMode.None).AuthorizeStateAsync(anonymous, token);
    }
}

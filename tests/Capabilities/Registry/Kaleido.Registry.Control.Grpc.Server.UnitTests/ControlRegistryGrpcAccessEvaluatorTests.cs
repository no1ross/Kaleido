using System.Security.Claims;
using Kaleido.Grpc.Server.Authorization;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class ControlRegistryGrpcAccessEvaluatorTests : SutFixture
{
    private readonly Mock<IKaleidoGrpcAuthorizer> authorization = new();

    private ControlRegistryGrpcAccessEvaluator CreateSut() => new(authorization.Object);

    [Fact]
    public async Task CanAccessAsync_UsesTheCurrentCallerAndHostPolicyGate()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        var access = new AuthorizationMetadata(Policy: null, Roles: ["reader"]);
        authorization.SetupGet(x => x.IsEnforced).Returns(true);
        authorization.Setup(x => x.CanAccessAsync(access, caller, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Assert.True(CreateSut().IsEnforced);
        Assert.True(await CreateSut().CanAccessAsync(access, caller, TestContext.Current.CancellationToken));
        authorization.Verify(x => x.CanAccessAsync(access, caller, It.IsAny<CancellationToken>()), Times.Once);
    }
}

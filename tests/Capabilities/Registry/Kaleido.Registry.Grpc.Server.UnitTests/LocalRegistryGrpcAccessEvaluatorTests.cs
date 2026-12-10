using System.Security.Claims;
using Kaleido.Grpc.Server.Authorization;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class LocalRegistryGrpcAccessEvaluatorTests : SutFixture
{
    private readonly Mock<IKaleidoGrpcAuthorizer> authorization = new();

    private LocalRegistryGrpcAccessEvaluator CreateSut() => new(authorization.Object);

    [Fact]
    public async Task CanAccessAsync_UsesOnlyTheAuthenticatedCallerAndTheHostGate()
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

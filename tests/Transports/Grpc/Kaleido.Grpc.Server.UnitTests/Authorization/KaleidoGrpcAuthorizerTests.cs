using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kaleido.Grpc.Server.Authorization.UnitTests;

public sealed class KaleidoGrpcAuthorizerTests : SutFixture
{
    private static readonly ClaimsPrincipal Caller = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "caller")], "test"));
    private static readonly ClaimsPrincipal Anonymous = new(new ClaimsIdentity());

    private readonly Mock<IAuthorizationService> _authorization = new();
    private readonly Mock<IAuthorizationPolicyProvider> _policies = new();
    private readonly List<(ClaimsPrincipal Principal, IAuthorizationRequirement[] Requirements)> _asked = [];

    public KaleidoGrpcAuthorizerTests() => Answer(succeeded: true);

    private KaleidoGrpcAuthorizer CreateSut(
        KaleidoAuthorizationMode mode = KaleidoAuthorizationMode.Authenticated,
        ILogger<KaleidoGrpcAuthorizer>? logger = null) =>
        new(new KaleidoServerOptions { AuthorizationMode = mode },
            _authorization.Object, _policies.Object, logger ?? NullLogger<KaleidoGrpcAuthorizer>.Instance);

    private void Answer(bool succeeded) =>
        _authorization.Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), null, It.IsAny<IEnumerable<IAuthorizationRequirement>>()))
            .Callback<ClaimsPrincipal, object?, IEnumerable<IAuthorizationRequirement>>((principal, _, requirements) =>
                _asked.Add((principal, [.. requirements])))
            .ReturnsAsync(succeeded ? AuthorizationResult.Success() : AuthorizationResult.Failed());

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(KaleidoAuthorizationMode.None, false)]
    [InlineData(KaleidoAuthorizationMode.Authenticated, true)]
    [InlineData(KaleidoAuthorizationMode.ZeroTrust, true)]
    public void IsEnforced_OnlyWhenModeIsNotNone(KaleidoAuthorizationMode mode, bool expected) =>
        Assert.Equal(expected, CreateSut(mode).IsEnforced);

    [Fact]
    public async Task None_AllowsWithoutCheckingPolicy()
    {
        Assert.True(await CreateSut(KaleidoAuthorizationMode.None).CanAccessAsync(new AuthorizationMetadata("missing", ["admin"]), Anonymous, Cancel));
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData(KaleidoAuthorizationMode.Authenticated)]
    [InlineData(KaleidoAuthorizationMode.ZeroTrust)]
    public async Task AllowAnonymous_AllowsWithoutCheckingPolicy(KaleidoAuthorizationMode mode)
    {
        Assert.True(await CreateSut(mode).CanAccessAsync(new AuthorizationMetadata(null, []) { AllowAnonymous = true }, Anonymous, Cancel));
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undeclared_AuthenticatedMode_RequiresAuthenticatedPolicy(bool empty)
    {
        Assert.True(await CreateSut().CanAccessAsync(empty ? AuthorizationMetadata.Unspecified : null, Caller, Cancel));
        var (principal, requirements) = Assert.Single(_asked);
        Assert.Same(Caller, principal);
        Assert.IsType<DenyAnonymousAuthorizationRequirement>(Assert.Single(requirements));
    }

    [Fact]
    public async Task Undeclared_WhenAuthorizationFails_DeniesAnonymousPrincipal()
    {
        Answer(succeeded: false);
        Assert.False(await CreateSut().CanAccessAsync(null, Anonymous, Cancel));
        Assert.Same(Anonymous, Assert.Single(_asked).Principal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undeclared_ZeroTrust_DeniesWithoutAsking(bool empty)
    {
        Assert.False(await CreateSut(KaleidoAuthorizationMode.ZeroTrust).CanAccessAsync(
            empty ? AuthorizationMetadata.Unspecified : null, Caller, Cancel));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Roles_UseAspNetAuthenticatedAndAnyRoleRequirements()
    {
        Assert.True(await CreateSut().CanAccessAsync(new AuthorizationMetadata(null, ["radiology", "admin"]), Caller, Cancel));
        var (principal, requirements) = Assert.Single(_asked);
        Assert.Same(Caller, principal);
        Assert.Contains(requirements, x => x is DenyAnonymousAuthorizationRequirement);
        Assert.Equal(["radiology", "admin"], Assert.Single(requirements.OfType<RolesAuthorizationRequirement>()).AllowedRoles);
    }

    [Fact]
    public async Task PolicyAndRoles_AreConjoinedUsingHostPolicy()
    {
        var requirement = new ClaimsAuthorizationRequirement("permit", allowedValues: null);
        _policies.Setup(x => x.GetPolicyAsync("named")).ReturnsAsync(new AuthorizationPolicy([requirement], []));

        Assert.True(await CreateSut(KaleidoAuthorizationMode.ZeroTrust).CanAccessAsync(
            new AuthorizationMetadata("named", ["radiology"]), Caller, Cancel));

        var requirements = Assert.Single(_asked).Requirements;
        Assert.Contains(requirement, requirements);
        Assert.Contains(requirements, x => x is DenyAnonymousAuthorizationRequirement);
        Assert.Contains(requirements, x => x is RolesAuthorizationRequirement);
    }

    [Fact]
    public async Task NamedPolicyWithoutRoles_StillRequiresAuthentication()
    {
        _policies.Setup(x => x.GetPolicyAsync("named")).ReturnsAsync(new AuthorizationPolicy(
            [new ClaimsAuthorizationRequirement("permit", allowedValues: null)], []));

        Assert.True(await CreateSut().CanAccessAsync(new AuthorizationMetadata("named", []), Caller, Cancel));
        Assert.Contains(Assert.Single(_asked).Requirements, x => x is DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public async Task FailedAspNetAuthorization_DeniesExplicitDeclaration()
    {
        Answer(succeeded: false);
        Assert.False(await CreateSut().CanAccessAsync(new AuthorizationMetadata(null, ["admin"]), Caller, Cancel));
    }

    [Fact]
    public async Task MissingNamedPolicy_FailsClosedAndLogsOnce()
    {
        var unknown = $"missing-{Guid.NewGuid():N}";
        _policies.Setup(x => x.GetPolicyAsync(unknown)).ReturnsAsync((AuthorizationPolicy?)null);
        var logger = new Mock<ILogger<KaleidoGrpcAuthorizer>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var sut = CreateSut(logger: logger.Object);

        Assert.False(await sut.CanAccessAsync(new AuthorizationMetadata(unknown, []), Caller, Cancel));
        Assert.False(await sut.CanAccessAsync(new AuthorizationMetadata(unknown, []), Caller, Cancel));

        Assert.Empty(_asked);
        logger.Verify(x => x.Log(LogLevel.Warning, It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(unknown, StringComparison.Ordinal)),
            null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }
}

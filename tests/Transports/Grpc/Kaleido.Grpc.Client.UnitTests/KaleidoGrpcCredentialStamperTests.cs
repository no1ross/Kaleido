using System.Security.Claims;
using Kaleido.Exceptions;
using Kaleido.Observability;

namespace Kaleido.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcCredentialStamperTests : SutFixture
{
    private readonly Mock<IKaleidoGrpcCredentials> credentials = new();
    private readonly Mock<IKaleidoInboundCallerAccessor> inbound = new();

    private KaleidoGrpcCredentialStamper CreateSut() => new(credentials.Object, inbound.Object);

    [Fact]
    public async Task ServiceOwn_UsesOnlyTheHostServiceCredential()
    {
        credentials.Setup(x => x.ServiceAuthorizationAsync(It.IsAny<CancellationToken>())).ReturnsAsync("Bearer service-token");

        var headers = await CreateSut().ServiceAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Bearer service-token", Assert.Single(headers).Value);
        credentials.Verify(x => x.CallerAuthorizationAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Bearer value\rforged")]
    [InlineData("Bearer value\nforged")]
    public async Task ServiceOwn_RejectsNewlinesInAuthorizationWithoutEchoingTheCredential(string credential)
    {
        credentials.Setup(x => x.ServiceAuthorizationAsync(It.IsAny<CancellationToken>())).ReturnsAsync(credential);

        var failure = await Assert.ThrowsAsync<KaleidoConfigurationException>(async () =>
            await CreateSut().ServiceAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.DoesNotContain("forged", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnonymousCaller_IsNeverUpgradedToTheServiceCredential()
    {
        inbound.SetupGet(x => x.IsInboundRequest).Returns(true);
        credentials.Setup(x => x.ServiceAuthorizationAsync(It.IsAny<CancellationToken>())).ReturnsAsync("Bearer service-token");

        var headers = await CreateSut().ForCallerAsync(TestContext.Current.CancellationToken);

        Assert.Empty(headers);
        credentials.Verify(x => x.ServiceAuthorizationAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AuthenticatedCaller_UsesOnlyTheCallerSpecificCredential()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        inbound.SetupGet(x => x.IsInboundRequest).Returns(true);
        inbound.SetupGet(x => x.Principal).Returns(caller);
        inbound.SetupGet(x => x.Credential).Returns("Bearer inbound-token");
        credentials.Setup(x => x.CallerAuthorizationAsync(caller, "Bearer inbound-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync("Bearer caller-token");

        var headers = await CreateSut().ForCallerAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Bearer caller-token", Assert.Single(headers).Value);
        credentials.Verify(x => x.ServiceAuthorizationAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AuthenticatedCallerWithoutCredential_IsRefusedBeforeSending()
    {
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        inbound.SetupGet(x => x.IsInboundRequest).Returns(true);
        inbound.SetupGet(x => x.Principal).Returns(caller);

        var failure = await Assert.ThrowsAsync<KaleidoConfigurationException>(async () =>
            await CreateSut().ForCallerAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }
}

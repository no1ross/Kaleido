using Kaleido.Exceptions;
using Kaleido.UnitTests;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;

namespace Kaleido.Transport.AspNet.UnitTests;

public sealed class KaleidoHttpListenerTransportCheckTests : SutFixture
{
    private static KaleidoHttpListenerTransportCheck CreateSut(KaleidoHttpServerOptions options, IServer server) => new(options, server);

    private static KaleidoHttpListenerTransportCheck CreateSut(KaleidoHttpServerOptions options, params string[] addresses)
    {
        var features = new FeatureCollection();
        var bindings = new ServerAddressesFeature();
        foreach (var address in addresses)
        {
            bindings.Addresses.Add(address);
        }

        features.Set<IServerAddressesFeature>(bindings);
        var server = new Mock<IServer>();
        server.SetupGet(instance => instance.Features).Returns(features);
        return CreateSut(options, server.Object);
    }

    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://127.0.0.1:1234")]
    [InlineData("http://service.internal")]
    public async Task StartedAsync_RejectsAnyPlaintextListener(string address)
    {
        var check = CreateSut(new KaleidoHttpServerOptions(), "https://localhost", address);
        var error = await Assert.ThrowsAsync<KaleidoConfigurationException>(() => check.StartedAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
        Assert.DoesNotContain(address, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartedAsync_RejectsUnavailableEffectiveAddresses()
    {
        var error = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            CreateSut(new KaleidoHttpServerOptions()).StartedAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public async Task StartedAsync_RejectsMissingAddressesFeature()
    {
        var server = new Mock<IServer>();
        server.SetupGet(instance => instance.Features).Returns(new FeatureCollection());

        var error = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            CreateSut(new KaleidoHttpServerOptions(), server.Object).StartedAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public async Task StartedAsync_RejectsMalformedEffectiveAddress()
    {
        var error = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            CreateSut(new KaleidoHttpServerOptions(), "not-an-origin").StartedAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public async Task StartedAsync_AllowsSecureListenerAndExplicitPlatformOptOut()
    {
        await CreateSut(new KaleidoHttpServerOptions(), "https://localhost").StartedAsync(TestContext.Current.CancellationToken);
        await CreateSut(new KaleidoHttpServerOptions { Transport = Kaleido.Transport.Contracts.KaleidoHttpTransport.SecuredByPlatform },
            "http://localhost").StartedAsync(TestContext.Current.CancellationToken);
    }
}

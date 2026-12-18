using Kaleido.Exceptions;
using Kaleido.UnitTests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Transport.AspNet.UnitTests;

public sealed class KaleidoHttpServerServiceCollectionExtensionsTests : SutFixture
{
    private static KaleidoServiceOptions ConfigureKaleido() =>
        new()
        {
            ServiceName = "test-service",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoServiceOptions).Assembly],
        };

    [Fact]
    public void AddHttp_WhenBuilderIsNull_Throws()
    {
        IKaleidoBuilder? builder = null;

        Assert.Throws<ArgumentNullException>(() => builder!.AddHttp());
    }

    [Fact]
    public void AddHttp_ReturnsSameBuilder()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());

        Assert.Same(builder, builder.AddHttp());
    }

    [Fact]
    public void AddHttp_RegistersGenericServicesAndOptions()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());

        builder.AddHttp();

        Assert.IsType<KaleidoHttpServerOptions>(Assert.Single(services, d => d.ServiceType == typeof(KaleidoHttpServerOptions)).ImplementationInstance);
        Assert.Contains(services, d => d.ServiceType == typeof(IKaleidoAuthorizer));
        Assert.Contains(services, d => d.ServiceType == typeof(IKaleidoExceptionHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IHttpContextAccessor));
    }

    [Fact]
    public void AddHttp_PreservesCodeProvidedCorrelationTrust()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());
        Func<HttpContext, bool> trust = context => context.User.Identity?.IsAuthenticated == true;
        var options = new KaleidoHttpServerOptions { TrustCorrelationIdentity = trust };

        builder.AddHttp(options);

        var registered = Assert.IsType<KaleidoHttpServerOptions>(Assert.Single(services, d => d.ServiceType == typeof(KaleidoHttpServerOptions)).ImplementationInstance);
        Assert.Same(trust, registered.TrustCorrelationIdentity);
    }

    [Fact]
    public void AddHttp_OverlaysCallerChainTrustedNetworksWithoutMutatingCodeOptions()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Http:CallerChain:TrustedNetworks:0"] = "10.0.0.0/8",
        }).Build();
        var options = new KaleidoHttpServerOptions
        {
            CallerChain = new KaleidoCallerChainOptions { TrustedNetworks = ["192.168.0.0/16"] },
        };

        services.AddKaleido(configuration, ConfigureKaleido()).AddHttp(options);

        var registered = Assert.IsType<KaleidoHttpServerOptions>(Assert.Single(services, d => d.ServiceType == typeof(KaleidoHttpServerOptions)).ImplementationInstance);
        Assert.Equal(["10.0.0.0/8"], registered.CallerChain.TrustedNetworks);
        Assert.Equal(["192.168.0.0/16"], options.CallerChain.TrustedNetworks);
    }

    [Fact]
    public void AddHttp_SnapshotsCodeProvidedTrustedNetworks()
    {
        var networks = new[] { "10.0.0.0/8" };
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());
        builder.AddHttp(new() { CallerChain = new() { TrustedNetworks = networks } });

        networks[0] = "0.0.0.0/0";
        var registered = Assert.IsType<KaleidoHttpServerOptions>(Assert.Single(services, d => d.ServiceType == typeof(KaleidoHttpServerOptions)).ImplementationInstance);
        Assert.Equal(["10.0.0.0/8"], registered.CallerChain.TrustedNetworks);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-ip-network")]
    public void AddHttp_RejectsInvalidCallerChainTrustedNetworks(string network)
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());

        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddHttp(new()
        {
            CallerChain = new() { TrustedNetworks = [network] },
        }));

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(KaleidoHttpServerOptions));
    }

    [Fact]
    public void AddHttp_OverlaysHealthPathsWithoutChangingTransportOrCallerChain()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Http:Health:LivePath"] = "/status/live-v1",
            ["Kaleido:Http:Health:ReadyPath"] = "/status/_ready.v1~",
        }).Build();
        var options = new KaleidoHttpServerOptions
        {
            CallerChain = new KaleidoCallerChainOptions { TrustedNetworks = ["10.0.0.0/8"] },
            Transport = KaleidoHttpTransport.SecuredByPlatform,
        };

        services.AddKaleido(configuration, ConfigureKaleido()).AddHttp(options);

        var registered = Assert.IsType<KaleidoHttpServerOptions>(Assert.Single(services, d => d.ServiceType == typeof(KaleidoHttpServerOptions)).ImplementationInstance);
        Assert.Equal("/status/live-v1", registered.Health.LivePath);
        Assert.Equal("/status/_ready.v1~", registered.Health.ReadyPath);
        Assert.Equal("/health/live", options.Health.LivePath);
        Assert.Equal(KaleidoHttpTransport.SecuredByPlatform, registered.Transport);
        Assert.Equal(["10.0.0.0/8"], registered.CallerChain.TrustedNetworks);
    }

    [Theory]
    [InlineData("live", "ready")]
    [InlineData("/same", "/same")]
    [InlineData("/Same", "/same")]
    [InlineData("/health/live?x=1", "/health/ready")]
    [InlineData("/health/live#fragment", "/health/ready")]
    [InlineData("/health/../ready", "/health/ready")]
    [InlineData("/health/./ready", "/health/ready")]
    [InlineData("/health/ready+", "/health/live")]
    [InlineData("/registry/status", "/health/ready")]
    [InlineData("/mcp", "/health/ready")]
    [InlineData("/processes/execute", "/health/ready")]
    [InlineData("/queryable", "/health/ready")]
    public void AddHttp_RejectsInvalidHealthPaths(string live, string ready)
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());

        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddHttp(new()
        {
            Health = new() { LivePath = live, ReadyPath = ready },
        }));

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public void AddHttp_RejectsInvalidConfiguredHealthPathBeforeRegistration()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Http:Health:ReadyPath"] = "/registry/status",
        }).Build();

        var error = Assert.Throws<KaleidoConfigurationException>(() => services.AddKaleido(configuration, ConfigureKaleido()).AddHttp());

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(KaleidoHttpServerOptions));
    }

    [Fact]
    public void AddHttp_CalledTwice_IsAConfigurationError()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());
        builder.AddHttp();

        var exception = Assert.Throws<KaleidoConfigurationException>(() => builder.AddHttp());

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, exception.Code);
    }

    [Theory]
    [InlineData("http://localhost", null, false)]
    [InlineData("http://localhost", "SecuredByPlatform", true)]
    [InlineData("https://localhost", null, true)]
    public async Task AddHttp_ValidatesEffectiveListenerAtStartup(string address, string? mode, bool allowed)
    {
        var webBuilder = WebApplication.CreateBuilder();
        webBuilder.WebHost.UseTestServer();
        webBuilder.WebHost.UseUrls(address);
        if (mode is not null)
        {
            webBuilder.Configuration["Kaleido:Http:Transport"] = mode;
        }

        webBuilder.Services.AddKaleido(webBuilder.Configuration, ConfigureKaleido()).AddHttp();
        await using var app = webBuilder.Build();
        if (allowed)
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
        }
        else
        {
            var error = await Assert.ThrowsAsync<KaleidoConfigurationException>(() => app.StartAsync(TestContext.Current.CancellationToken));
            Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
        }
    }

    [Fact]
    public void AddHttp_InvalidCodeTransport_IsAConfigurationError()
    {
        var services = new ServiceCollection();
        var builder = services.AddKaleido(new ConfigurationBuilder().Build(), ConfigureKaleido());

        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddHttp(new()
        {
            Transport = (KaleidoHttpTransport)99,
        }));

        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public void AddHttp_InvalidTransport_IsAConfigurationError()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Http:Transport"] = "Warn",
        }).Build();
        var error = Assert.Throws<KaleidoConfigurationException>(() => services.AddKaleido(config, ConfigureKaleido()).AddHttp());
        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public void AddHttp_AddsNothingToTheHostsPipeline()
    {
        var webBuilder = WebApplication.CreateBuilder();
        webBuilder.WebHost.UseTestServer();
        var before = webBuilder.Services.Count(x => x.ServiceType == typeof(IStartupFilter));

        webBuilder.Services.AddKaleido(webBuilder.Configuration, ConfigureKaleido()).AddHttp();

        Assert.Equal(before, webBuilder.Services.Count(x => x.ServiceType == typeof(IStartupFilter)));
    }
}

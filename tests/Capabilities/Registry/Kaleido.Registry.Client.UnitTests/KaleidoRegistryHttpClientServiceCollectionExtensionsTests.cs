using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class KaleidoRegistryHttpClientServiceCollectionExtensionsTests : SutFixture
{
    private static readonly Dictionary<string, string?> Gateway = new() { ["Kaleido:Client:BaseUrl"] = "https://gateway.internal" };

    private static IKaleidoBuilder Builder(Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IKaleidoInboundCallerAccessor>(_ => Mock.Of<IKaleidoInboundCallerAccessor>());
        services.AddScoped<IKaleidoCorrelationContextAccessor>(_ => Mock.Of<IKaleidoCorrelationContextAccessor>());
        var identity = new KaleidoServiceOptions { ServiceName = "code-sets", ServiceVersion = "3" };
        services.AddSingleton(identity);
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        builder.Setup(x => x.ServiceOptions).Returns(identity);
        return builder.Object;
    }

    [Fact]
    public void AddRegistryHttpParticipation_RegistersTheNamedClientAndHydrationLifecycle()
    {
        var builder = Builder(Gateway);
        builder.AddRegistryHttpParticipation();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>());
        Assert.Contains(provider.GetServices<IHostedService>(), service => service.GetType().Name == "CentralRegistrySync");
        Assert.Contains(provider.GetServices<IHostedService>(), service => service.GetType().Name == "ControlRegistryRegistrar");
        Assert.False(provider.GetRequiredService<ControlRegistryRegistrar>().Publishes);
        var registrations = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        var ready = Assert.Single(registrations, x => x.Name == RegistrationHealthCheck.Name);
        Assert.Contains("ready", ready.Tags);
        Assert.True(ready.Timeout > TimeSpan.Zero && ready.Timeout <= TimeSpan.FromSeconds(2));
        var dependency = Assert.Single(registrations, x => x.Name == RegistryDependencyHealthCheck.Name);
        Assert.Contains("dependency", dependency.Tags);
        Assert.DoesNotContain("ready", dependency.Tags);
        Assert.Equal(TimeSpan.FromSeconds(2), dependency.Timeout);
        Assert.NotEmpty(provider.GetServices<IHttpMessageHandlerBuilderFilter>());
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(KaleidoHttpRegistryClient.ClientName);
        Assert.Equal(new Uri("https://gateway.internal/"), client.BaseAddress);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PipelineBeforeOrAfterRegistryParticipation_UsesOneHydratedLifecycle(bool pipelineFirst)
    {
        var builder = Builder(new Dictionary<string, string?>(Gateway));
        if (pipelineFirst)
        {
            builder.AddKaleidoHttpClientPipeline().AddRegistryHttpParticipation();
        }
        else
        {
            builder.AddRegistryHttpParticipation().AddKaleidoHttpClientPipeline();
        }

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetServices<IHostedService>(), service => service.GetType().Name == "CentralRegistrySync");
        Assert.Single(provider.GetServices<IHostedService>(), service => service.GetType().Name == "ControlRegistryRegistrar");
    }

    [Fact]
    public void AddRegistryHttpClient_RegistersNoHostedParticipant()
    {
        var builder = Builder(Gateway);
        builder.AddRegistryHttpClient();

        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType?.Name is "CentralRegistrySync" or "ControlRegistryRegistrar");
    }

    [Fact]
    public void AddRegistryHttpClient_RejectsARegistryClientSelectedByAnotherTransport()
    {
        var builder = Builder(Gateway);
        builder.Services.AddScoped<IKaleidoRegistryClient>(_ => Mock.Of<IKaleidoRegistryClient>());
        var count = builder.Services.Count;

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRegistryHttpClient());

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.Equal(count, builder.Services.Count);
    }

    [Fact]
    public void AddLocalRegistryHttpClient_RegistersDirectResolverWithoutCentralParticipation()
    {
        var builder = Builder(Gateway);
        builder.AddLocalRegistryHttpClient();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.IsType<KaleidoLocalRegistryTargetResolver>(scope.ServiceProvider.GetRequiredService<IKaleidoRegistryTargetResolver>());
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), service => service.GetType().Name is "CentralRegistrySync" or "ControlRegistryRegistrar");
    }

    [Fact]
    public void AddLocalRegistryHttpClient_DirectTargetsWarmTheSameCacheUsedAcrossScopes()
    {
        var builder = Builder(new Dictionary<string, string?>
        {
            ["Kaleido:Client:Targets:0:ServiceName"] = "member",
            ["Kaleido:Client:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Client:Targets:0:BaseUrl"] = "https://member.test/",
        });
        builder.AddLocalRegistryHttpClient().AddLocalRegistryHttpClient();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var registrations = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        Assert.Single(registrations, x => x.Name == RegistryDependencyHealthCheck.Name);
        Assert.DoesNotContain(registrations, x => x.Name == RegistrationHealthCheck.Name);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        Assert.IsType<KaleidoLocalRegistryWarmup>(Assert.Single(provider.GetServices<IHostedService>(), x => x is KaleidoLocalRegistryWarmup));
        Assert.Same(first.ServiceProvider.GetRequiredService<KaleidoLocalRegistryCacheState>(),
            second.ServiceProvider.GetRequiredService<KaleidoLocalRegistryCacheState>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalAndCentralRegistration_AlwaysChooseCentralWhenParticipationIsExplicit(bool localFirst)
    {
        var builder = Builder(Gateway);
        if (localFirst)
        {
            builder.AddLocalRegistryHttpClient().AddRegistryHttpParticipation();
        }
        else
        {
            builder.AddRegistryHttpParticipation().AddLocalRegistryHttpClient();
        }

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.IsType<KaleidoRegistryTargetResolver>(scope.ServiceProvider.GetRequiredService<IKaleidoRegistryTargetResolver>());
    }

    [Fact]
    public void AddRegistryHttpParticipation_RequiresTheGatewayBaseUrl()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => Builder([]).AddRegistryHttpParticipation());
        Assert.Equal(HttpClientErrorCodes.MissingBaseUrl, exception.Code);
    }

    [Fact]
    public void AddRegistryHttpParticipation_RejectsDirectTargetsWithoutReplacingLocalResolution()
    {
        var builder = Builder(new()
        {
            ["Kaleido:Client:Targets:0:ServiceName"] = "member",
            ["Kaleido:Client:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Client:Targets:0:BaseUrl"] = "https://member.test/",
        });
        builder.AddLocalRegistryHttpClient();

        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRegistryHttpParticipation());

        Assert.Equal(HttpClientErrorCodes.MissingBaseUrl, error.Code);
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(ICentralRegistrySource));
    }

    [Fact]
    public void AddRegistryHttpParticipation_RejectsEmbeddedCredentialsWithoutEchoingThem()
    {
        var settings = new Dictionary<string, string?> { ["Kaleido:Client:BaseUrl"] = "http://user:secret@gateway.internal/" };
        var exception = Assert.Throws<KaleidoConfigurationException>(() => Builder(settings).AddRegistryHttpParticipation());
        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, exception.Code);
        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRegistryHttpParticipation_RejectsAnExistingAuthoritySource()
    {
        var builder = Builder(Gateway);
        builder.Services.AddSingleton(Mock.Of<IKaleidoRegistrySource>());
        var original = builder.Services.Single(x => x.ServiceType == typeof(IKaleidoRegistrySource));

        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddRegistryHttpParticipation());

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, error.Code);
        Assert.Same(original, builder.Services.Single(x => x.ServiceType == typeof(IKaleidoRegistrySource)));
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType?.Name is "CentralRegistrySync" or "ControlRegistryRegistrar");
    }

    [Fact]
    public void AddRegistryHttpParticipation_IsIdempotent()
    {
        var builder = Builder(Gateway);
        builder.AddRegistryHttpParticipation().AddRegistryHttpParticipation();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetServices<IHostedService>(), service => service.GetType().Name == "ControlRegistryRegistrar");
        var registrations = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        Assert.Equal(2, registrations.Count);
        Assert.Single(registrations, x => x.Name == RegistrationHealthCheck.Name);
        Assert.Single(registrations, x => x.Name == RegistryDependencyHealthCheck.Name);
    }

    [Fact]
    public void AddRegistryHttpParticipation_WhenBuilderIsNull_Throws()
    {
        IKaleidoBuilder? builder = null;
        Assert.Throws<ArgumentNullException>(() => builder!.AddRegistryHttpParticipation());
        Assert.Throws<ArgumentNullException>(() => builder!.AddRegistryHttpClient());
    }
}

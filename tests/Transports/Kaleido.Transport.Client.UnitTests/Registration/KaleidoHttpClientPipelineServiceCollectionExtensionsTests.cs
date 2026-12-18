using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Kaleido.Transport.Client.Registration.UnitTests;

public sealed class KaleidoHttpClientPipelineServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private sealed class HostCredentialHandler : DelegatingHandler;

    private static IKaleidoBuilder Builder(IServiceCollection services, string? gateway = "https://gateway.test/", string? onBehalfOfCalls = null, bool directTargets = false, string? transport = null, string targetOrigin = "https://member.test")
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        var settings = new Dictionary<string, string?> { ["Kaleido:Client:BaseUrl"] = gateway };
        if (transport is not null)
        {
            settings["Kaleido:Http:Transport"] = transport;
        }

        if (onBehalfOfCalls is not null)
        {
            settings["Kaleido:Client:OnBehalfOfCalls"] = onBehalfOfCalls;
        }

        if (directTargets)
        {
            settings["Kaleido:Client:Targets:0:ServiceName"] = "member";
            settings["Kaleido:Client:Targets:0:ServiceVersion"] = "1";
            settings["Kaleido:Client:Targets:0:BaseUrl"] = targetOrigin;
            settings["Kaleido:Client:Targets:1:ServiceName"] = "orders";
            settings["Kaleido:Client:Targets:1:ServiceVersion"] = "2";
            settings["Kaleido:Client:Targets:1:BaseUrl"] = "https://orders.test";
        }

        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return builder.Object;
    }

    [Fact]
    public void AddPipeline_BindsClientOwnerSectionAndNestedResilience()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.SetupGet(x => x.Services).Returns(services);
        builder.SetupGet(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Client:BaseUrl"] = "https://gateway.test/",
            ["Kaleido:Client:Resilience:TotalTimeout"] = "00:00:15",
        }).Build());

        builder.Object.AddKaleidoHttpClientPipeline();

        var options = Assert.IsType<KaleidoClientOptions>(services.Single(x => x.ServiceType == typeof(KaleidoClientOptions)).ImplementationInstance);
        Assert.Equal("https://gateway.test/", options.BaseUrl);
        Assert.Equal(TimeSpan.FromSeconds(15), options.Resilience.TotalTimeout);
    }

    [Fact]
    public void AddPipelineAndNamedClient_UseTheOneGatewayAndSharedHandlerPolicy()
    {
        var services = new ServiceCollection();
        var builder = Builder(services);
        builder.AddKaleidoClientHandler<HostCredentialHandler>();
        builder.AddKaleidoHttpClientPipeline().AddKaleidoHttpClientPipeline();
        builder.AddKaleidoNamedClient("kaleido-registry");

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("kaleido-registry");
        Assert.Equal(new Uri("https://gateway.test/"), client.BaseAddress);
        Assert.Single(services, x => x.ImplementationInstance is KaleidoClientHandlerRegistration);
        Assert.Single(services, x => x.ImplementationInstance is KaleidoHttpClientName);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService));
    }

    [Fact]
    public void AddPipeline_DirectTargetsReuseOneNamedClientWithoutAGatewayAddress()
    {
        var services = new ServiceCollection();
        var builder = Builder(services, gateway: null, directTargets: true);
        builder.AddKaleidoHttpClientPipeline();
        builder.AddKaleidoNamedClient("kaleido-process");

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("kaleido-process");
        Assert.Null(client.BaseAddress);
        Assert.Single(services, x => x.ImplementationInstance is KaleidoHttpClientName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddNamedClient_DisablesAutomaticRedirectsInBothDiscoveryModes(bool direct)
    {
        var services = new ServiceCollection();
        var builder = Builder(services, gateway: direct ? null : "https://gateway.test/", directTargets: direct);
        builder.AddKaleidoHttpClientPipeline();
        builder.AddKaleidoNamedClient("kaleido-process");

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler("kaleido-process");
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler ?? throw new InvalidOperationException("The named client has no primary handler.");
        }

        Assert.False(Assert.IsType<HttpClientHandler>(handler).AllowAutoRedirect);
    }

    [Fact]
    public async Task AddNamedClient_LogsANonSuccessForItsRemoteServiceWithoutQueryOrCredentials()
    {
        var services = new ServiceCollection();
        var logger = new RecordingLogger();
        services.AddSingleton<ILogger<KaleidoClientCallLoggingHandler>>(logger);
        var builder = Builder(services);
        builder.AddKaleidoHttpClientPipeline();
        builder.AddKaleidoNamedClient("kaleido-process");
        services.Configure<HttpClientFactoryOptions>("kaleido-process", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new BadRequestHandler()));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("kaleido-process");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/catalog/1/processes/state?credential=do-not-log");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer do-not-log");
        request.Options.Set(KaleidoClientCallLoggingHandler.TargetService, "catalog");
        KaleidoCallContext.MarkServiceOwn(request);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("catalog", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("do-not-log", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamedClient_OpenCircuitRemainsVisibleAfterTheLastCallIsRecordedSuccessful()
    {
        var services = new ServiceCollection();
        var builder = Builder(services, gateway: "https://member.test/");
        builder.AddKaleidoHttpClientPipeline(new KaleidoClientOptions
        {
            BaseUrl = "https://member.test/",
            Resilience = new KaleidoResilienceOptions { MaxRetryAttempts = 0, CircuitBreakerMinimumThroughput = 2 },
        });
        builder.AddKaleidoNamedClient("kaleido-process");
        services.Configure<HttpClientFactoryOptions>("kaleido-process", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new ServiceUnavailableHandler()));
        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("kaleido-process");
        var origin = new Uri("https://member.test/");
        for (var index = 0; index < 2; index++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/registry");
            KaleidoCallContext.MarkServiceOwn(request);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        var state = provider.GetRequiredService<KaleidoDependencyState>();
        state.Observe(origin, HttpStatusCode.OK);
        Assert.False(state.Available(origin, resilienceEnabled: true));
    }

    [Theory]
    [InlineData("http://localhost/")]
    [InlineData("http://gateway.test/")]
    public void AddPipeline_DefaultRejectsPlaintextGatewayEvenOnLoopback(string origin)
    {
        var error = Assert.Throws<KaleidoConfigurationException>(() => Builder(new ServiceCollection(), origin).AddKaleidoHttpClientPipeline());
        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, error.Code);
        Assert.DoesNotContain(origin, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddPipeline_DefaultRejectsPlaintextDirectTarget()
    {
        var error = Assert.Throws<KaleidoConfigurationException>(() => Builder(new ServiceCollection(), gateway: null,
            directTargets: true, targetOrigin: "http://localhost").AddKaleidoHttpClientPipeline());
        Assert.Equal(HttpClientErrorCodes.InvalidClientOptions, error.Code);
    }

    [Theory]
    [InlineData("http://localhost/", "SecuredByPlatform")]
    [InlineData("https://gateway.test/", "RequireHttps")]
    public void AddPipeline_AllowsExplicitPlatformSecurityOrHttps(string origin, string mode)
    {
        var services = new ServiceCollection();
        Builder(services, origin, transport: mode).AddKaleidoHttpClientPipeline();
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(KaleidoClientOptions));
    }

    [Theory]
    [InlineData("Warn")]
    [InlineData("Invalid")]
    [InlineData("99")]
    public void AddPipeline_RejectsInvalidTransportMode(string mode)
    {
        var error = Assert.Throws<KaleidoConfigurationException>(() => Builder(new ServiceCollection(), transport: mode).AddKaleidoHttpClientPipeline());
        Assert.Equal(ConfigurationErrorCodes.InvalidHttpOptions, error.Code);
    }

    [Fact]
    public void AddPipeline_MissingGateway_UsesThePublishedErrorCode()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => Builder(new ServiceCollection(), gateway: null).AddKaleidoHttpClientPipeline());

        Assert.Equal(HttpClientErrorCodes.MissingBaseUrl, exception.Code);
    }

    [Theory]
    [InlineData(null, KaleidoOnBehalfOfCalls.Forward)]
    [InlineData("Forward", KaleidoOnBehalfOfCalls.Forward)]
    [InlineData("Exchange", KaleidoOnBehalfOfCalls.Exchange)]
    public void AddPipeline_UsesTheConfiguredCallerTokenMode(string? configured, KaleidoOnBehalfOfCalls expected)
    {
        var services = new ServiceCollection();
        Builder(services, onBehalfOfCalls: configured).AddKaleidoHttpClientPipeline();

        Assert.Equal(expected, Assert.Single(services.Select(descriptor => descriptor.ImplementationInstance).OfType<KaleidoClientOptions>()).OnBehalfOfCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(42)]
    [InlineData("")]
    [InlineData(" ")]
    public void RequireServiceName_RejectsKeysWithoutAServiceName(object? key)
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(key.RequireServiceName);

        Assert.Equal(HttpClientErrorCodes.UnknownClient, exception.Code);
    }

    [Fact]
    public void RequireServiceName_KeepsTheNamedService()
    {
        Assert.Equal("radiology", ((object)"radiology").RequireServiceName());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-gateway")]
    [InlineData("ftp://gateway.test/")]
    [InlineData("http://")]
    [InlineData("http://user:secret@gateway.test/")]
    [InlineData("https://name:password@gateway.test/")]
    public void AddPipeline_RejectsAnInvalidGateway(string? gateway)
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => Builder(new ServiceCollection(), gateway).AddKaleidoHttpClientPipeline());
        Assert.Contains("BaseUrl", exception.Message, StringComparison.Ordinal);
    }

    private sealed class BadRequestHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    private sealed class ServiceUnavailableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class RecordingLogger : ILogger<KaleidoClientCallLoggingHandler>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((level, formatter(state, exception)));
    }
}

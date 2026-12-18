using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kaleido.Clients;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Registry.Client;
using Kaleido.Testing.Identity;
using Kaleido.Transport.Client.Registration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Hosting.AspNet.FunctionalTests;

public sealed class KaleidoHttpCompositionFunctionalTests
{
    private const string ProcessUrl = "/processes/steps/revieworderstep";
    private const string QueryUrl = "/queryable/catalogsource/query";

    [Fact]
    public async Task ComposedService_MapsBothCapabilitiesWithoutAnAuthorityEndpoint_AndKeepsHostRoutesIsolated()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.Authenticated);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer", "host-allowed"]));

        using var query = await client.PostAsJsonAsync(QueryUrl, new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var records = await query.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("one", records.GetProperty("results")[0].GetProperty("name").GetString());
        using var step = await client.PostAsJsonAsync(ProcessUrl,
            new ExecuteStepRequest<Scenarios.ReviewOrderStep> { ProcessStep = new Scenarios.ReviewOrderStep { Code = "A-1" } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, step.StatusCode);
        var result = await step.Content.ReadFromJsonAsync<ProcessResult>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(Assert.IsType<ProcessResult>(result).Steps).ExecutionStatus);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/registry", TestContext.Current.CancellationToken)).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal("outside", await client.GetStringAsync("/outside", TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(QueryUrl, new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task AThrowingHostEndpoint_UsesTheHostErrorPageWithoutKaleidoHeaders()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.None, hostExceptionHandling: true);
        using var client = Client(app);
        using var response = await client.GetAsync("/outside/boom", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("host error page", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(response.Headers.Contains(KaleidoCorrelationHeaders.RequestId));
    }

    [Fact]
    public async Task AnOrdinaryHostEndpoint_GetsNoKaleidoCorrelationHeaders()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.None, hostExceptionHandling: true);
        using var client = Client(app);
        using var response = await GetAsync(client, "/outside", requestId: "req-1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains(KaleidoCorrelationHeaders.RequestId));
    }

    [Fact]
    public async Task AKaleidoStateEndpoint_EchoesATrustedRequestIdEvenForNotFound()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.None, hostExceptionHandling: true);
        using var client = Client(app);
        using var response = await GetAsync(client, $"/processes/{Guid.Empty:D}", requestId: "req-1");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("req-1", Assert.Single(response.Headers.GetValues(KaleidoCorrelationHeaders.RequestId)));
    }

    [Fact]
    public async Task AMalformedProcessHeader_IsKaleidos400InsteadOfTheHostErrorPage()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.None, hostExceptionHandling: true);
        using var client = Client(app);
        using var response = await GetAsync(client, $"/processes/{Guid.Empty:D}", processId: "not-a-guid");
        await AssertArgumentErrorAsync(response, KaleidoCorrelationHeaders.ProcessId);
    }

    [Fact]
    public async Task ANonGuidProcessRoute_IsKaleidos400InsteadOfTheHostErrorPage()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.None, hostExceptionHandling: true);
        using var client = Client(app);
        using var response = await GetAsync(client, "/processes/not-a-guid");
        await AssertArgumentErrorAsync(response, "not-a-guid");
    }

    private static HttpClient Client(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer", "host-allowed"]));
        return client;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? requestId = null, string? processId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (requestId is not null)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.RequestId, requestId);
        }

        if (processId is not null)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.ProcessId, processId);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task AssertArgumentErrorAsync(HttpResponseMessage response, string named)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains(KaleidoErrorCodes.ArgumentError, body, StringComparison.Ordinal);
        Assert.Contains(named, body, StringComparison.Ordinal);
        Assert.DoesNotContain("host error page", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExplicitSelection_MapsOnlyTheChosenCapability(bool processOnly)
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.Authenticated,
            mapProcess: processOnly, mapQueryable: !processOnly);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer", "host-allowed"]));
        using var query = await client.PostAsJsonAsync(QueryUrl, new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        using var process = await client.PostAsJsonAsync(ProcessUrl,
            new ExecuteStepRequest<Scenarios.ReviewOrderStep> { ProcessStep = new Scenarios.ReviewOrderStep { Code = "A-1" } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);

        Assert.Equal(processOnly ? HttpStatusCode.NotFound : HttpStatusCode.OK, query.StatusCode);
        Assert.Equal(processOnly ? HttpStatusCode.OK : HttpStatusCode.NotFound, process.StatusCode);
    }

    [Fact]
    public async Task AuthenticatedMode_MapsAnUndeclaredStepForAnAuthenticatedCaller()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.Authenticated, mapQueryable: false);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["host-allowed"]));

        using var response = await client.PostAsJsonAsync("/processes/steps/undeclaredstep",
            new ExecuteStepRequest<Scenarios.UndeclaredStep> { ProcessStep = new Scenarios.UndeclaredStep() },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DefaultAuthorizationMode_RejectsAnonymousAndAdmitsAnAuthenticatedCaller()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.Authenticated, mapQueryable: false, useDefaultAuthorizationMode: true, requireHostPolicy: false);
        using var client = app.GetTestClient();
        var step = new ExecuteStepRequest<Scenarios.UndeclaredStep> { ProcessStep = new Scenarios.UndeclaredStep() };
        using var anonymous = await client.PostAsJsonAsync("/processes/steps/undeclaredstep", step,
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["host-allowed"]));
        using var admitted = await client.PostAsJsonAsync("/processes/steps/undeclaredstep", step,
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
    }

    [Fact]
    public async Task Conventions_AddedBeforeOrAfterCapabilityMapping_ApplyToBothNotTheHost()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.Authenticated, conventionsBeforeMapping: true);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer"]));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(QueryUrl, new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(ProcessUrl,
            new ExecuteStepRequest<Scenarios.ReviewOrderStep> { ProcessStep = new Scenarios.ReviewOrderStep { Code = "A-1" } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal("outside", await client.GetStringAsync("/outside", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ZeroTrust_OnlyExplicitlyAuthorizedSourcesAndStepsAreMapped()
    {
        await using var app = await StartServiceAsync(KaleidoAuthorizationMode.ZeroTrust);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer", "viewer", "host-allowed"]));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/queryable/undeclaredsource/query", new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/queryable/undeclaredsource/undeclaredview/query", new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/processes/steps/undeclaredstep", new { processStep = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        var undeclared = new ExecuteProcessRequest
        {
            Steps = [new ProcessStepRequest
            {
                StepName = nameof(Scenarios.UndeclaredStep),
                Request = JsonSerializer.SerializeToElement(new Scenarios.UndeclaredStep(), KaleidoJsonOptions.Options),
            }],
        };
        using var deniedGeneric = await client.PostAsJsonAsync("/processes/execute", undeclared,
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedGeneric.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/queryable/undeclaredsource/visibleview/query", new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(QueryUrl, new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(ProcessUrl,
            new ExecuteStepRequest<Scenarios.ReviewOrderStep> { ProcessStep = new Scenarios.ReviewOrderStep { Code = "A-1" } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).StatusCode);
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob", ["viewer", "host-allowed"]));
        using var deniedDeclared = await client.PostAsJsonAsync(ProcessUrl,
            new ExecuteStepRequest<Scenarios.ReviewOrderStep> { ProcessStep = new Scenarios.ReviewOrderStep { Code = "A-2" } },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedDeclared.StatusCode);
    }

    [Fact]
    public async Task OneCallHosting_MapsLocalCatalogAndInstalledCapabilitiesWithoutACentralAuthority()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy => policy.RequireRole("registry-reader")));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = type => type.Namespace == typeof(Scenarios.ReviewOrderStep).Namespace,
        })
            .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.ZeroTrust }, LocalReaderPolicy = "registry-reader" })
            .AddInMemoryProviders();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleido();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader", "reviewer"]));

        using var local = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        var catalog = Assert.IsType<RegistryDocument>(await local.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version), (catalog.Contract.Name, catalog.Contract.Version));
        var service = Assert.Single(catalog.Services);
        Assert.Equal(("clinic", "1"), (service.Id.Name, service.Id.Version));
        var source = Assert.Single(service.Queryables, queryable => queryable.Id == nameof(Scenarios.CatalogSource));
        Assert.DoesNotContain(service.Queryables, queryable => queryable.Id == nameof(Scenarios.UndeclaredSource));
        Assert.Contains(source.Bindings, binding => binding is { Operation: "query", Method: "POST", Path: QueryUrl });
        var process = Assert.Single(service.Processes);
        Assert.Contains(process.Bindings, binding => binding is { Operation: "execute", Method: "POST", Path: "/processes/execute" });
        Assert.Contains(process.Bindings, binding => binding is { Operation: "state", Method: "GET", Path: "/processes/{processId}" });
        var stepDefinition = Assert.Single(process.Steps, step => step.Id == nameof(Scenarios.ReviewOrderStep));
        Assert.Contains(stepDefinition.Bindings, binding => binding is { Operation: "execute", Method: "POST", Path: ProcessUrl });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken)).StatusCode);
        using var query = await client.PostAsJsonAsync(QueryUrl, new { query = new { } }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);

        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        using var full = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        var unfiltered = Assert.IsType<RegistryDocument>(await full.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version), (unfiltered.Contract.Name, unfiltered.Contract.Version));
        var fullService = Assert.Single(unfiltered.Services);
        Assert.Equal(service.Id, fullService.Id);
        var undeclared = Assert.Single(fullService.Queryables, queryable => queryable.Id == nameof(Scenarios.UndeclaredSource));
        Assert.Contains(undeclared.Bindings, binding => binding is { Operation: "query", Method: "POST", Path: "/queryable/undeclaredsource/query" });
        Assert.NotEqual(local.Headers.ETag, full.Headers.ETag);
    }

    [Fact]
    public async Task ReaderOnlyHost_MapsHealthAtConfiguredPathsWithoutCapabilityOrRegistryEndpoints()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Configuration["Kaleido:Http:Health:LivePath"] = "/status/live";
        builder.Configuration["Kaleido:Http:Health:ReadyPath"] = "/status/ready";
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCapabilities().AddHttp();
        var app = builder.Build();
        app.MapKaleido();
        app.MapKaleido();
        app.MapGet("/outside", () => Results.Text("outside"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        await using (app)
        {
            using var client = app.GetTestClient();
            Assert.Equal("outside", await client.GetStringAsync("/outside", TestContext.Current.CancellationToken));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/status/live", TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/status/ready", TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/registry", TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/processes/execute", TestContext.Current.CancellationToken)).StatusCode);
        }
    }

    [Fact]
    public async Task ComposedPublisher_WithBaseUrlParticipatesWithoutAddClients()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Client:BaseUrl"] = "https://gateway.test/",
        });
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = type => type.Namespace == typeof(Scenarios.ReviewOrderStep).Namespace,
        }).AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
            .AddInMemoryProviders();
        await using var app = builder.Build();

        Assert.Single(app.Services.GetServices<IHostedService>(), service => service.GetType().Name == "CentralRegistrySync");
        Assert.Single(app.Services.GetServices<IHostedService>(), service => service.GetType().Name == "ControlRegistryRegistrar");
    }

    [Fact]
    public void ReaderOnlyHost_WithConfiguredBaseUrlDoesNotPublish()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Kaleido:Client:BaseUrl"] = "https://gateway.test/";
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddHosting();

        Assert.DoesNotContain(kaleido.Services, service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Name is "CentralRegistrySync" or "ControlRegistryRegistrar");
    }

    [Fact]
    public async Task ComposedPublisher_CodeSuppliedBaseUrlParticipatesWithoutAddClients()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = type => type.Namespace == typeof(Scenarios.ReviewOrderStep).Namespace,
        }).AddKaleidoHttpClientPipeline(new() { BaseUrl = "https://gateway.test/" })
            .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
            .AddInMemoryProviders();
        await using var app = builder.Build();

        Assert.Single(app.Services.GetServices<IHostedService>(), service => service.GetType().Name == "CentralRegistrySync");
        Assert.Single(app.Services.GetServices<IHostedService>(), service => service.GetType().Name == "ControlRegistryRegistrar");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ComposedPublisher_BaseUrlAndClientsInEitherOrderStartOneParticipant(bool hostingFirst)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:Client:BaseUrl"] = "https://gateway.test/" });
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = type => type.Namespace == typeof(Scenarios.ReviewOrderStep).Namespace,
        });
        if (hostingFirst)
        {
            kaleido.AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } }).AddClients().AddRegistryHttpParticipation();
        }
        else
        {
            kaleido.AddClients().AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } }).AddRegistryHttpParticipation();
        }

        await using var app = builder.Build();
        Assert.Single(app.Services.GetServices<IHostedService>(), service => service.GetType().Name == "CentralRegistrySync");
        Assert.Single(app.Services.GetServices<IHostedService>(), service => service.GetType().Name == "ControlRegistryRegistrar");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComposedAuthority_RejectsCentralClientParticipationInEitherOrder(bool authorityFirst)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Kaleido:Client:BaseUrl"] = "https://gateway.test/" });
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        });
        if (authorityFirst)
        {
            kaleido.AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });
            Assert.Throws<KaleidoConfigurationException>(() => kaleido.AddClients());
            Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Name == "CentralRegistrySync");
        }
        else
        {
            kaleido.AddClients();
            var source = builder.Services.Single(service => service.ServiceType.Name == "IKaleidoRegistrySource");
            Assert.Throws<KaleidoConfigurationException>(() => kaleido.AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }));
            Assert.Same(source, builder.Services.Single(service => service.ServiceType.Name == "IKaleidoRegistrySource"));
        }
    }

    [Fact]
    public void ComposedAuthority_DirectTargetClientsKeepTheAuthoritySource()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Client:Targets:0:ServiceName"] = "orders",
            ["Kaleido:Client:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Client:Targets:0:BaseUrl"] = "https://orders.internal/",
        });
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        });
        kaleido.AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }).AddClients();

        Assert.Contains(builder.Services, service => service.ServiceType.Name == "IKaleidoRegistrySource");
        Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Name == "CentralRegistrySync");
    }

    [Fact]
    public async Task ComposedAuthority_MapKaleidoMapsOnlyTheCentralRegistry()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddInMemoryRegistryStore();
        await using var app = builder.Build();
        app.MapKaleido();
        await app.StartAsync(TestContext.Current.CancellationToken);

        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/registry/status", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ProcessUrl, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task ComposedAuthority_RejectsNoneOutsideDevelopment()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddInMemoryRegistryStore();
        await using var app = builder.Build();

        var error = Assert.Throws<KaleidoConfigurationException>(app.MapKaleido);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComposedHosts_RejectMixedRolesInEitherRegistrationOrder(bool serviceFirst)
    {
        var builder = WebApplication.CreateBuilder();
        var host = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        });
        var serviceOptions = new KaleidoHostingOptions { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } };
        if (serviceFirst)
        {
            host.AddHosting(serviceOptions);
            Assert.Throws<KaleidoConfigurationException>(() => host.AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }));
        }
        else
        {
            host.AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None });
            Assert.Throws<KaleidoConfigurationException>(() => host.AddHosting(serviceOptions));
        }
    }

    [Fact]
    public async Task AuthorityHost_MapsOnlyTheCentralRegistryWithoutARegistryParticipant()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("registry-reader", policy => policy.RequireRole("reader"));
            options.AddPolicy("registry-registrant", policy => policy.RequireRole("registrant"));
        });
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddHttp()
            .AddControlRegistry(new KaleidoRegistryOptions { ReaderPolicy = "registry-reader", RegistrantPolicy = "registry-registrant" })
            .AddInMemoryRegistryStore()
            .AddRegistryHttpServer();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleido().MapCentralRegistry();
        app.MapGet("/outside", () => Results.Text("outside"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader-app", ["reader"]));
        using var response = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ProcessUrl, TestContext.Current.CancellationToken)).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal("outside", await client.GetStringAsync("/outside", TestContext.Current.CancellationToken));
    }

    private static async Task<WebApplication> StartServiceAsync(KaleidoAuthorizationMode mode, bool conventionsBeforeMapping = false,
        bool mapProcess = true, bool mapQueryable = true, bool hostExceptionHandling = false, bool useDefaultAuthorizationMode = false,
        bool requireHostPolicy = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = mode == KaleidoAuthorizationMode.None ? Environments.Development : Environments.Production,
        });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("host-policy", policy => policy.RequireRole("host-allowed")));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = type => type.Namespace == typeof(Scenarios.ReviewOrderStep).Namespace,
        })
            .AddCapabilities(serverOptions: useDefaultAuthorizationMode ? new() : new() { AuthorizationMode = mode })
            .AddInMemoryProviders()
            .AddHttp()
            .AddProcessHttpServer();
        var app = builder.Build();
        if (hostExceptionHandling)
        {
            app.UseExceptionHandler(handler => handler.Run(context =>
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return context.Response.WriteAsync("host error page");
            }));
        }

        app.UseAuthentication();
        app.UseAuthorization();
        var kaleido = app.MapKaleido();
        if (requireHostPolicy && conventionsBeforeMapping)
        {
            kaleido.RequireAuthorization("host-policy");
        }

        if (mapQueryable)
        {
            Assert.Same(kaleido, kaleido.MapQueryable());
        }

        if (mapProcess)
        {
            Assert.Same(kaleido, kaleido.MapProcess());
        }

        if (requireHostPolicy && !conventionsBeforeMapping)
        {
            kaleido.RequireAuthorization("host-policy");
        }

        app.MapGet("/outside", () => Results.Text("outside"));
        if (hostExceptionHandling)
        {
            app.MapGet("/outside/boom", IResult () => throw new InvalidOperationException("host failure"));
        }

        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }
}

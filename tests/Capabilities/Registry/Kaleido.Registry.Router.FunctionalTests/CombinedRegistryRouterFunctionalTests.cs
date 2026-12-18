using System.Net;
using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Registry.Server;
using Kaleido.Server;
using Kaleido.Testing.Identity;
using Kaleido.Transport.Contracts;
using Kaleido.Transport.Contracts.Process;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Yarp.ReverseProxy.Forwarder;

namespace Kaleido.Registry.Router.FunctionalTests;

public sealed class CombinedRegistryRouterFunctionalTests
{
    [Fact]
    public async Task ProductionCombinedHost_RejectsUnauthenticatedAuthority()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(CombinedRegistryRouterFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistryRouter(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }).AddInMemoryRegistryStore();
        await using var app = builder.Build();

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(app.MapKaleidoRegistryRouter).Code);
    }

    [Fact]
    public async Task CombinedHost_ForwardsOnlyApprovedPublishedPathAndVersion()
    {
        var destination = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        destination.WebHost.UseTestServer().UseUrls("https://localhost");
        destination.Services.AddTestJwtBearer();
        destination.Services.AddAuthorization(options => options.AddPolicy("read", policy => policy.RequireRole("reader")));
        await using var service = destination.Build();
        service.UseAuthentication();
        service.UseAuthorization();
        var forwarded = 0;
        service.MapPost("/queryable/items/query", (HttpContext context) =>
        {
            Interlocked.Increment(ref forwarded);
            Assert.False(context.Request.Headers.ContainsKey(KaleidoTargetHeaders.ServiceName));
            Assert.False(context.Request.Headers.ContainsKey(KaleidoTargetHeaders.ServiceVersion));
            return Results.Ok("from-approved-origin");
        }).RequireAuthorization("read");
        service.MapPost("/processes/execute", (HttpContext context) =>
        {
            Assert.Equal("00000000-0000-0000-0000-000000000123", context.Request.Headers[KaleidoCorrelationHeaders.RequestId].ToString());
            Assert.Equal("step-123", context.Request.Headers[KaleidoIdempotencyHeaders.IdempotencyKey].ToString());
            return Results.Ok("from-approved-process");
        }).RequireAuthorization("read");
        service.MapGet("/processes/{processId:guid}", (Guid processId) => Results.Ok(processId)).RequireAuthorization("read");
        await service.StartAsync(TestContext.Current.CancellationToken);

        var time = new FakeTimeProvider();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddSingleton<TimeProvider>(time);
        var forwarder = new Mock<IForwarderHttpClientFactory>();
        forwarder.Setup(x => x.CreateClient(It.IsAny<ForwarderHttpClientContext>()))
            .Returns(() => new HttpMessageInvoker(service.GetTestServer().CreateHandler()));
        builder.Services.AddSingleton(forwarder.Object);
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(CombinedRegistryRouterFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistryRouter(new()
        {
            Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://catalog.test/" }],
        }, serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }).AddInMemoryRegistryStore();
        await using var app = builder.Build();
        app.MapKaleidoRegistryRouter();
        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration,
            Assert.Throws<KaleidoConfigurationException>(app.MapKaleidoRegistryRouter).Code);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
        var registration = new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Service = new ServiceReference { Name = "catalog", Version = "1" },
            BuildVersion = "1.0.0",
            InstanceId = Guid.NewGuid(),
            Processes = [new ProcessDefinition
            {
                Id = "orders",
                Bindings = [
                    new BindingDefinition { Operation = "execute", Method = "POST", Path = "/processes/execute" },
                    new BindingDefinition { Operation = "state", Method = "GET", Path = "/processes/{processId}" },
                ],
            }],
            Queryables = [new QueryableDefinition
            {
                Id = "items",
                Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/items/query" }],
            }],
        };
        using var published = await client.PostAsJsonAsync("/registry/instances", registration, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var proxy = app.Services.GetRequiredService<RegistryRouterProxyConfigProvider>();
        await proxy.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Contains(proxy.GetConfig().Routes, route => route.Match.Path == "/processes/execute");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        request.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        request.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"]));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("from-approved-origin", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        using var process = new HttpRequestMessage(HttpMethod.Post, "/processes/execute");
        process.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        process.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        process.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"]));
        process.Headers.Add(KaleidoCorrelationHeaders.RequestId, "00000000-0000-0000-0000-000000000123");
        process.Headers.Add(KaleidoIdempotencyHeaders.IdempotencyKey, "step-123");
        using var executed = await client.SendAsync(process, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, executed.StatusCode);
        Assert.Contains("from-approved-process", await executed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        var processId = Guid.NewGuid();
        using var state = new HttpRequestMessage(HttpMethod.Get, $"/processes/{processId:D}");
        state.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        state.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        state.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"]));
        using var read = await client.SendAsync(state, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Contains(processId.ToString("D"), await read.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.OrdinalIgnoreCase);
        using var registryRequest = new HttpRequestMessage(HttpMethod.Get, "/registry/status");
        registryRequest.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        registryRequest.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        using var status = await client.SendAsync(registryRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var restricted = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        restricted.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        restricted.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        restricted.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        using var forbidden = await client.SendAsync(restricted, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var wrongVersion = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        wrongVersion.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        wrongVersion.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "2");
        using var denied = await client.SendAsync(wrongVersion, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        using var duplicate = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        duplicate.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, ["catalog", "unapproved"]);
        duplicate.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        using var ambiguous = await client.SendAsync(duplicate, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, ambiguous.StatusCode);
        using var compound = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        compound.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, "catalog;unapproved");
        compound.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        using var ambiguousValue = await client.SendAsync(compound, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, ambiguousValue.StatusCode);
        using var quoted = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        quoted.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, "\"catalog\"");
        quoted.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        using var quotedValue = await client.SendAsync(quoted, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, quotedValue.StatusCode);
        using var missing = await client.PostAsync("/queryable/items/query", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var unknownProcess = await client.PostAsync("/processes/steps/not-published", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, unknownProcess.StatusCode);
        using var processRoot = await client.GetAsync("/processes", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, processRoot.StatusCode);
        using var queryableRoot = await client.GetAsync("/queryable", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, queryableRoot.StatusCode);
        using var wrongPath = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/other");
        wrongPath.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        wrongPath.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        using var unsafeRoute = await client.SendAsync(wrongPath, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, unsafeRoute.StatusCode);
        Assert.Equal(1, forwarded);
        Assert.Single(forwarder.Invocations);

        using var removal = await client.DeleteAsync($"/registry/instances/{registration.InstanceId:D}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        await proxy.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Contains(proxy.GetConfig().Routes, route => route.Match.Path == "/processes/execute");

        builder.Configuration["Kaleido:Registry:Router:Targets:0:BaseUrl"] = "https://user:secret@catalog.test/";
        ((IConfigurationRoot)builder.Configuration).Reload();
        Assert.Empty(proxy.GetConfig().Routes);
        using var revoked = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        revoked.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        revoked.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        revoked.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"]));
        using var refused = await client.SendAsync(revoked, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(1, forwarded);
    }
}

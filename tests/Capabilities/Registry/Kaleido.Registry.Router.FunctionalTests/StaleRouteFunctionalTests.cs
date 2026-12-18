using System.Net;
using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry.Server;
using Kaleido.Server;
using Kaleido.Transport.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace Kaleido.Registry.Router.FunctionalTests;

public sealed class StaleRouteFunctionalTests
{
    [Fact]
    public async Task RevokedApproval_RejectsAnAlreadyMappedYarpEndpointBeforeForwarding()
    {
        var destination = WebApplication.CreateBuilder();
        destination.WebHost.UseTestServer().UseUrls("https://localhost");
        await using var service = destination.Build();
        var forwarded = 0;
        service.MapPost("/queryable/items/query", () =>
        {
            Interlocked.Increment(ref forwarded);
            return Results.Ok();
        });
        await service.StartAsync(TestContext.Current.CancellationToken);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        var forwarder = new Mock<IForwarderHttpClientFactory>();
        forwarder.Setup(x => x.CreateClient(It.IsAny<ForwarderHttpClientContext>()))
            .Returns(() => new HttpMessageInvoker(service.GetTestServer().CreateHandler()));
        builder.Services.AddSingleton(forwarder.Object);
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(StaleRouteFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddCentralRegistryRouter(new()
        {
            Targets = [new() { ServiceName = "catalog", ServiceVersion = "1", BaseUrl = "https://catalog.test/" }],
        }, serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }).AddInMemoryRegistryStore();
        builder.Services.AddSingleton<HeldProxyConfigProvider>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IProxyConfigProvider>(services => services.GetRequiredService<HeldProxyConfigProvider>()));
        await using var app = builder.Build();
        app.MapKaleidoRegistryRouter();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        using var published = await client.PostAsJsonAsync("/registry/instances", new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Service = new ServiceReference { Name = "catalog", Version = "1" },
            BuildVersion = "1.0.0",
            InstanceId = Guid.NewGuid(),
            Queryables = [new QueryableDefinition
            {
                Id = "items",
                Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/items/query" }],
            }],
        }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var router = app.Services.GetRequiredService<RegistryRouterProxyConfigProvider>();
        await router.RefreshAsync(TestContext.Current.CancellationToken);
        var held = app.Services.GetRequiredService<HeldProxyConfigProvider>();
        held.Publish(router.GetConfig());

        using var ready = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ready.CancelAfter(TimeSpan.FromSeconds(10));
        while (Volatile.Read(ref forwarded) == 0)
        {
            ready.Token.ThrowIfCancellationRequested();
            using var initial = Request();
            using var result = await client.SendAsync(initial, ready.Token);
            if (result.StatusCode != HttpStatusCode.OK)
            {
                Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
                await Task.Yield();
            }
        }

        Assert.Single(held.GetConfig().Routes);
        builder.Configuration["Kaleido:Registry:Router:Targets:0:BaseUrl"] = "https://user:secret@catalog.test/";
        ((IConfigurationRoot)builder.Configuration).Reload();
        Assert.Empty(router.GetConfig().Routes);
        Assert.Single(held.GetConfig().Routes);

        using var revoked = Request();
        using var refused = await client.SendAsync(revoked, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(1, forwarded);
    }

    private static HttpRequestMessage Request()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/queryable/items/query");
        request.Headers.Add(KaleidoTargetHeaders.ServiceName, "catalog");
        request.Headers.Add(KaleidoTargetHeaders.ServiceVersion, "1");
        return request;
    }
}

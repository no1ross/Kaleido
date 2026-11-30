using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Kaleido.Registry.Http.Server.FunctionalTests;

public sealed class KaleidoLocalRegistryFunctionalTests
{
    [Fact]
    public async Task LocalService_ExposesOnlyItsOwnRegistryWithoutCentralParticipation()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(KaleidoLocalRegistryFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddLocalRegistryHttpServer();
        await using var app = builder.Build();
        app.MapKaleidoLocalRegistry();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var catalog = Assert.IsType<KaleidoRegistry>(await response.Content.ReadFromJsonAsync<KaleidoRegistry>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Empty(catalog.Processes);
        Assert.Empty(catalog.Queryables);
        var route = Assert.Single(catalog.Routes);
        Assert.Equal(("member", "2"), (route.ServiceName, route.ServiceVersion));
        Assert.Empty(route.Transports);
        Assert.NotNull(response.Headers.ETag);

        using var previous = new HttpRequestMessage(HttpMethod.Get, "/registry");
        previous.Headers.IfNoneMatch.Add(response.Headers.ETag);
        using var unchanged = await client.SendAsync(previous, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        using var versioned = await client.GetAsync("/member/2/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, versioned.StatusCode);
        using var central = await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, central.StatusCode);
    }
}

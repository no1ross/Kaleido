using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.DualTransport.FunctionalTests;

public sealed class DualTransportRegistryFunctionalTests
{
    [Fact]
    public async Task HttpAndGrpcReadOneCachedServiceLocalV1Snapshot()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(DualTransportRegistryFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddHttp()
            .AddLocalRegistryHttpServer("registry-reader")
            .AddLocalRegistryGrpcServer("registry-reader");
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoLocalRegistry();
        app.MapKaleidoLocalRegistryGrpc();
        await app.StartAsync(TestContext.Current.CancellationToken);

        var credential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(credential, app.GetTestServer().CreateHandler()),
        });
        using var reader = new KaleidoLocalRegistryGrpcClient(channel, new ServiceReference { Name = "clinic", Version = "1" });
        var grpcDocument = await reader.ReadAsync(TestContext.Current.CancellationToken);

        using var http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = credential;
        using var response = await http.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var httpDocument = await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(grpcDocument, KaleidoJsonOptions.Options),
            JsonSerializer.SerializeToElement(Assert.IsType<RegistryDocument>(httpDocument), KaleidoJsonOptions.Options)));
        Assert.Equal($"W/\"{grpcDocument.Snapshot.Revision}\"", response.Headers.ETag?.ToString());
        Assert.Same(grpcDocument, await reader.ReadAsync(TestContext.Current.CancellationToken));

        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/registry");
        conditional.Headers.IfNoneMatch.Add(Assert.IsType<EntityTagHeaderValue>(response.Headers.ETag));
        using var unchanged = await http.SendAsync(conditional, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
    }

    private sealed class AuthorizationHandler(AuthenticationHeaderValue credential, HttpMessageHandler inner)
        : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = credential;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

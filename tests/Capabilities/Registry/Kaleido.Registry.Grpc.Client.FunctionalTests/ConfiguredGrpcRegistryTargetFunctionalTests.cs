using System.Net.Http.Headers;
using Grpc.Net.Client;
using Kaleido.Exceptions;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Grpc.Client.FunctionalTests;

public sealed class ConfiguredGrpcRegistryTargetFunctionalTests
{
    [Fact]
    public async Task ExplicitGrpcClientReadsConfiguredOriginButRejectsAnUnpublishedGrpcRoute()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        var credential = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        HttpMessageHandler? handler = null;
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            Assemblies = [typeof(ConfiguredGrpcRegistryTargetFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddLocalRegistryGrpcServer("registry-reader")
            .AddLocalRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(credential,
                    handler ?? throw new InvalidOperationException("The test server has not started.")),
            }));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoLocalRegistryGrpc();
        await app.StartAsync(TestContext.Current.CancellationToken);
        handler = app.GetTestServer().CreateHandler();
        using var scope = app.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryTargetResolver>();

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            resolver.ResolveAsync("clinic", "1", ["grpc"], TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        await Assert.ThrowsAsync<KaleidoConfigurationException>(() => resolver.ResolveAsync("clinic", "1", ["http"], TestContext.Current.CancellationToken));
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

using System.Net.Http.Headers;
using System.Security.Claims;
using Grpc.Net.Client;
using Kaleido.Eventing;
using Kaleido.Queryable.Grpc.Client.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Client.FunctionalTests;

public sealed class QueryableGrpcClientFunctionalTests
{
    [Fact]
    public async Task PinnedDirectClient_QueriesAPublishedGrpcSourceWithFilterAndServiceCredential()
    {
        await using var publisher = BuildPublisher();
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        var reader = TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"]));
        var queryToken = TestJwtAuthentication.Bearer(TestTokenIssuer.App("consumer", ["reader", "viewer"])).ToString();
        var channelsCreated = 0;
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Targets:0:ServiceName"] = "clinic",
            ["Kaleido:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Targets:0:BaseUrl"] = "http://localhost/",
        });
        builder.Services.AddSingleton<IKaleidoGrpcCredentials>(new ServiceCredentials(queryToken));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "consumer",
            ServiceVersion = "1",
            Assemblies = [typeof(QueryableGrpcClientFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddLocalRegistryGrpcClient(origin => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new AuthorizationHandler(reader, publisher.GetTestServer().CreateHandler()),
            }))
            .AddQueryableGrpcClients(origin =>
            {
                Interlocked.Increment(ref channelsCreated);
                return GrpcChannel.ForAddress(origin, new GrpcChannelOptions
                {
                    HttpHandler = publisher.GetTestServer().CreateHandler(),
                });
            });
        await using var consumer = builder.Build();
        using var scope = consumer.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>().GetClient("clinic", "1");
        var filter = new QueryFilterNode(new QueryFilterCondition("count", FilterOperator.GreaterThan, [1]), Group: null);

        var result = await client.QuerySourceAsync<CatalogRecord>(nameof(CatalogSource),
            new QueryRequest(new QueryBody(Filter: filter)), TestContext.Current.CancellationToken);

        Assert.Equal("two", Assert.Single(result.Results).Name);
        Assert.Equal(1, result.TotalCount);

        var view = await client.QueryViewAsync<CatalogViewParameters, CatalogViewRecord>(nameof(CatalogSource), nameof(CatalogView),
            new QueryRequest<CatalogViewParameters>(new CatalogViewParameters { Category = "all" },
                new QueryBody(Page: new QueryPage(Size: 1, Offset: 1))), TestContext.Current.CancellationToken);
        Assert.Equal(2, view.TotalCount);
        Assert.Equal("two", Assert.Single(view.Results).Name);
        Assert.Equal(1, channelsCreated);
    }

    private static WebApplication BuildPublisher()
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
            Assemblies = [typeof(CatalogSource).Assembly],
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Queryable.Grpc.Client.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddEventing()
            .AddQueryable()
            .AddQueryableGrpcServer()
            .AddLocalRegistryGrpcServer("registry-reader")
            .AddInMemoryProviders();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapQueryableGrpc();
        app.MapKaleidoLocalRegistryGrpc();
        return app;
    }

    private sealed class ServiceCredentials(string token) : IKaleidoGrpcCredentials
    {
        public ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(token);

        public ValueTask<string?> CallerAuthorizationAsync(ClaimsPrincipal caller, string? inboundAuthorization,
            CancellationToken cancellationToken) => ValueTask.FromResult<string?>(inboundAuthorization);
    }

    private sealed class AuthorizationHandler(AuthenticationHeaderValue authorization, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = authorization;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

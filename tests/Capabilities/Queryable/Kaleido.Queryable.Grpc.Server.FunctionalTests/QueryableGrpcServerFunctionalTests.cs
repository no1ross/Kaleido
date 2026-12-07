using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Eventing;
using Kaleido.Queryable.Grpc.Server.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Queryable.Grpc.Server.FunctionalTests;

public sealed class QueryableGrpcServerFunctionalTests
{
    [Fact]
    public async Task AuthenticatedSourceQuery_UsesPublishedGrpcBindingAndTheNeutralRuntime()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var readerChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.App("registry-reader", ["registry-reader"])));
        using var registryReader = new KaleidoLocalRegistryGrpcClient(readerChannel,
            new ServiceReference { Name = "clinic", Version = "1" });
        var catalog = await registryReader.ReadAsync(TestContext.Current.CancellationToken);
        var route = Assert.Single(Assert.Single(catalog.Routing).Transports);
        Assert.Equal("grpc", route.Transport);
        var published = Assert.Single(Assert.Single(catalog.Services).Queryables, source => source.Id == nameof(CatalogSource));
        var binding = Assert.Single(published.Bindings, candidate => candidate.Transport == "grpc");
        Assert.Equal(ProtoQueryable.Descriptor.FullName, binding.Grpc?.Service);
        Assert.Equal("Query", binding.Grpc?.Method);
        using var userChannel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"])));
        var client = new ProtoQueryable.KaleidoQueryableClient(userChannel);
        var query = new QueryRequestV1 { Source = published.Id };
        query.Filter = new QueryFilterV1
        {
            Condition = new QueryConditionV1
            {
                Field = Assert.Single(published.Fields, field => field.Id == "name").Id,
                Operator = "equals",
                ValuesJson = { ByteString.CopyFromUtf8("\"one\"") },
            },
        };

        var result = await client.QueryAsync(query, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, result.TotalCount);
        Assert.Equal("one", JsonSerializer.Deserialize<CatalogRecord>(Assert.Single(result.Rows).ValueJson.Span,
            JsonSerializerOptions.Web)?.Name);
    }

    [Fact]
    public async Task ViewQuery_HasIndependentAuthorizationParametersAndPaging()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("viewer", ["viewer"])));
        var client = new ProtoQueryable.KaleidoQueryableClient(channel);
        var request = new QueryRequestV1
        {
            Source = nameof(CatalogSource),
            View = nameof(CatalogView),
            ParametersJson = ByteString.CopyFrom(JsonSerializer.SerializeToUtf8Bytes(new CatalogViewParameters { Category = "all" })),
            Page = new QueryPageV1 { Size = 1, Offset = 1 },
        };

        var reply = await client.QueryAsync(request, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, reply.TotalCount);
        Assert.Equal(1, reply.Offset);
        Assert.Equal("two", JsonSerializer.Deserialize<CatalogViewRecord>(Assert.Single(reply.Rows).ValueJson.Span,
            JsonSerializerOptions.Web)?.Name);
        var denied = await Assert.ThrowsAsync<RpcException>(async () => await client.QueryAsync(
            new QueryRequestV1 { Source = nameof(CatalogSource) }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
    }

    [Fact]
    public async Task MalformedDynamicFilter_IsRejectedWithoutReflectingItsValue()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"])));
        var client = new ProtoQueryable.KaleidoQueryableClient(channel);
        var request = new QueryRequestV1
        {
            Source = nameof(CatalogSource),
            Filter = new QueryFilterV1
            {
                Condition = new QueryConditionV1
                {
                    Field = "name",
                    Operator = "equals",
                    ValuesJson = { ByteString.CopyFromUtf8("{private") },
                },
            },
        };

        var failure = await Assert.ThrowsAsync<RpcException>(async () => await client.QueryAsync(request,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(StatusCode.InvalidArgument, failure.StatusCode);
        Assert.Contains(failure.Trailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == QueryableErrorCodes.InvalidFilterValue);
        Assert.DoesNotContain("private", failure.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownHostPolicy_DeniesTheQueryableSourceInsteadOfReturningAnUnfilteredRow()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["reader"])));
        var client = new ProtoQueryable.KaleidoQueryableClient(channel);

        var failure = await Assert.ThrowsAsync<RpcException>(async () => await client.QueryAsync(
            new QueryRequestV1 { Source = nameof(PolicySource) }, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(StatusCode.PermissionDenied, failure.StatusCode);
        Assert.Contains(failure.Trailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == QueryableErrorCodes.AccessDenied);
    }

    [Fact]
    public async Task UnprivilegedCaller_CannotExecuteThePublishedSource()
    {
        await using var app = BuildHost();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var channel = Channel(app, TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice")));
        var client = new ProtoQueryable.KaleidoQueryableClient(channel);

        var failure = await Assert.ThrowsAsync<RpcException>(async () => await client.QueryAsync(
            new QueryRequestV1 { Source = nameof(CatalogSource) }, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(StatusCode.PermissionDenied, failure.StatusCode);
        Assert.Contains(failure.Trailers, trailer => trailer.Key == "kaleido-error-code" && trailer.Value == QueryableErrorCodes.AccessDenied);
    }

    private static WebApplication BuildHost()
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
            TypeFilter = type => type.Namespace?.StartsWith("Kaleido.Queryable.Grpc.Server.FunctionalTests.Scenarios", StringComparison.Ordinal) == true,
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

    private static GrpcChannel Channel(WebApplication app, AuthenticationHeaderValue authorization) =>
        GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = new AuthorizationHandler(authorization, app.GetTestServer().CreateHandler()),
        });

    private sealed class AuthorizationHandler(AuthenticationHeaderValue authorization, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = authorization;
            return base.SendAsync(request, cancellationToken);
        }
    }
}

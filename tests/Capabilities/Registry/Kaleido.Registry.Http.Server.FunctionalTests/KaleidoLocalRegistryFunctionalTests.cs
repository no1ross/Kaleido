using System.Net;
using System.Net.Http.Json;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable;
using Kaleido.Queryable.Http;
using Kaleido.Queryable.Query;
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
        var catalog = Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version), (catalog.Contract.Name, catalog.Contract.Version));
        var service = Assert.Single(catalog.Services);
        Assert.Empty(service.Processes);
        Assert.Empty(service.Queryables);
        Assert.Equal(RegistryAvailabilityNames.NotReported, service.Availability.Status);
        var route = Assert.Single(catalog.Routing);
        Assert.Equal(("member", "2"), (route.Service.Name, route.Service.Version));
        Assert.Empty(route.Transports);
        Assert.NotNull(response.Headers.ETag);

        using var pinned = new HttpRequestMessage(HttpMethod.Get, "/registry");
        pinned.Headers.TryAddWithoutValidation("X-Kaleido-Registry-Contract-Version", RegistryContractNames.Version);
        using var pinnedResponse = await client.SendAsync(pinned, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, pinnedResponse.StatusCode);

        using var unsupported = new HttpRequestMessage(HttpMethod.Get, "/registry");
        unsupported.Headers.TryAddWithoutValidation("X-Kaleido-Registry-Contract-Version", "2.0");
        using var refused = await client.SendAsync(unsupported, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotAcceptable, refused.StatusCode);
        var error = Assert.IsType<RegistryErrorResponse>(await refused.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(RegistryContractNames.Version, error.Contract.Version);
        Assert.Equal("registry_unsupported_contract_version", Assert.Single(error.Errors).Code);

        using var previous = new HttpRequestMessage(HttpMethod.Get, "/registry");
        previous.Headers.IfNoneMatch.Add(response.Headers.ETag);
        using var unchanged = await client.SendAsync(previous, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        using var versioned = await client.GetAsync("/member/2/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, versioned.StatusCode);
        using var central = await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, central.StatusCode);
    }

    [Fact]
    public async Task LocalQueryable_PublishesTheSameV1FieldsAndInstalledHttpBinding()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(KaleidoLocalRegistryFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(MembersSource),
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddQueryable()
            .AddQueryableHttpBindings()
            .AddLocalRegistryHttpServer();
        await using var app = builder.Build();
        app.MapKaleidoLocalRegistry();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        var queryable = Assert.Single(Assert.Single(document.Services).Queryables);

        Assert.Equal(nameof(MembersSource), queryable.Id);
        Assert.Equal("name", Assert.Single(queryable.Fields).Id);
        Assert.Equal(["equals"], Assert.Single(queryable.Fields).Capabilities?.Filter?.Operators);
        Assert.Equal("name", Assert.Single(Assert.IsType<PagingDefinition>(queryable.Paging).DefaultSort).Field);
        Assert.Equal("/queryable/memberssource/query", Assert.Single(queryable.Bindings).Http?.Path);
        Assert.Equal("/", Assert.Single(Assert.Single(document.Routing).Transports).Http?.BasePath);
        Assert.NotNull(response.Headers.ETag);
    }

    public sealed record MemberContext : IQueryContext
    {
        [Filterable(FilterOperator.Equals)]
        [Sortable]
        public string Name { get; init; } = string.Empty;
    }

    [QuerySource(DisplayName = "Members", Description = "Local member search", DefaultSortField = nameof(MemberContext.Name))]
    [Pageable(DefaultSize = 10, MaxSize = 100)]
    public sealed class MembersSource : IQuerySource<MemberContext>
    {
        public IQueryable<MemberContext> CreateQuery(QueryExecutionContext executionContext) =>
            Array.Empty<MemberContext>().AsQueryable();
    }
}

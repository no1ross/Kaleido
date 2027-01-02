using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Queryable;
using Kaleido.Queryable.Hosting;
using Kaleido.Queryable.Query;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Hosting.FunctionalTests;

public sealed class KaleidoLocalRegistryFunctionalTests
{
    [Fact]
    public async Task DirectLocalRegistry_MapsAnonymousLiveAndOnlyReadyTaggedChecksOnce()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().Build());
        var ready = true;
        builder.Services.AddHealthChecks()
            .AddCheck("unrelated-failure", () => HealthCheckResult.Unhealthy())
            .AddCheck("ready-dependency", () => ready ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(), tags: ["ready"]);
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(KaleidoLocalRegistryFunctionalTests).Assembly],
            TypeFilter = _ => false,
        }).AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None }).AddHttp().AddLocalRegistryHttpServer();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoLocalRegistry();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
        ready = false;
        using var unavailable = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.DoesNotContain("ready-dependency", await unavailable.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/registry", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task LocalService_ExposesOnlyItsOwnRegistryWithoutCentralParticipation()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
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
        Assert.Equal(("member", "2"), (service.Id.Name, service.Id.Version));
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
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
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
        Assert.Equal("text", Assert.Single(queryable.Fields).ItemType);
        Assert.Null(queryable.Result?.ItemSchema.Properties?["name"].ItemType);
        using var wire = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var resultField = wire.RootElement.GetProperty("services")[0].GetProperty("queryables")[0]
            .GetProperty("result").GetProperty("itemSchema").GetProperty("properties").GetProperty("name");
        Assert.False(resultField.TryGetProperty("itemType", out _));
        Assert.Equal(["equals"], Assert.Single(queryable.Fields).Capabilities?.Filter?.Operators);
        Assert.Equal("name", Assert.Single(Assert.IsType<PagingDefinition>(queryable.Paging).DefaultSort).Field);
        Assert.Equal("/queryable/memberssource/query", Assert.Single(queryable.Bindings).Path);
        Assert.NotNull(response.Headers.ETag);
    }

    [Fact]
    public async Task LocalRegistry_ReaderPolicyReturnsFullCatalog_ButUserReadsAndEtagsAreCallerScoped()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddTestJwtBearer();
        builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
            policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(KaleidoLocalRegistryFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(MembersSource),
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddHttp()
            .AddQueryable()
            .AddQueryableHttpBindings()
            .AddLocalRegistryHttpServer("registry-reader");
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoLocalRegistry();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");

        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        using var complete = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        var full = Assert.IsType<RegistryDocument>(await complete.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(nameof(MembersSource), Assert.Single(Assert.Single(full.Services).Queryables).Id);
        Assert.True(complete.Headers.CacheControl?.Private);
        Assert.True(complete.Headers.CacheControl?.NoCache);
        Assert.True(complete.Headers.ETag?.IsWeak);

        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice"));
        using var hidden = new HttpRequestMessage(HttpMethod.Get, "/registry");
        hidden.Headers.IfNoneMatch.Add(Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(complete.Headers.ETag));
        using var denied = await client.SendAsync(hidden, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Empty(Assert.IsType<RegistryDocument>(await denied.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.NotEqual(complete.Headers.ETag, denied.Headers.ETag);

        client.DefaultRequestHeaders.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        using var bobRequest = new HttpRequestMessage(HttpMethod.Get, "/registry");
        bobRequest.Headers.IfNoneMatch.Add(Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(denied.Headers.ETag));
        using var bob = await client.SendAsync(bobRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, bob.StatusCode);
        Assert.NotEqual(denied.Headers.ETag, bob.Headers.ETag);

        using var unchangedRequest = new HttpRequestMessage(HttpMethod.Get, "/registry");
        unchangedRequest.Headers.IfNoneMatch.Add(Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(bob.Headers.ETag));
        using var unchanged = await client.SendAsync(unchangedRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        using var anonymousRequest = new HttpRequestMessage(HttpMethod.Get, "/registry");
        anonymousRequest.Headers.IfNoneMatch.Add(Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(bob.Headers.ETag));
        using var anonymous = await client.SendAsync(anonymousRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.Empty(Assert.IsType<RegistryDocument>(await anonymous.Content.ReadFromJsonAsync<RegistryDocument>(
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.NotEqual(bob.Headers.ETag, anonymous.Headers.ETag);
        Assert.True(anonymous.Headers.ETag?.IsWeak);
        Assert.True(anonymous.Headers.CacheControl?.Private);

        using var repeat = new HttpRequestMessage(HttpMethod.Get, "/registry");
        repeat.Headers.IfNoneMatch.Add(Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(anonymous.Headers.ETag));
        using var notModified = await client.SendAsync(repeat, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
    }

    public sealed record MemberContext : IQueryContext
    {
        [Filterable(FilterOperator.Equals)]
        [Sortable]
        [InputItem(InputItemType.Text)]
        public string Name { get; init; } = string.Empty;
    }

    [QuerySource(DisplayName = "Members", Description = "Local member search", DefaultSortField = nameof(MemberContext.Name))]
    [KaleidoAuthorization(Roles = "staff")]
    [Pageable(DefaultSize = 10, MaxSize = 100)]
    public sealed class MembersSource : IQuerySource<MemberContext>
    {
        public IQueryable<MemberContext> CreateQuery(QueryExecutionContext executionContext) =>
            Array.Empty<MemberContext>().AsQueryable();
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Registry.Hosting.FunctionalTests;

public sealed class RegistryHttpServerFunctionalTests
{
    [Fact]
    public async Task ProductionAuthority_RejectsUnauthenticatedRegistration()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(RegistryHttpServerFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddControlRegistry()
            .AddInMemoryRegistryStore()
            .AddRegistryHttpServer();
        await using var app = builder.Build();

        var error = Assert.Throws<KaleidoConfigurationException>(app.MapKaleidoControlRegistry);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

    [Fact]
    public async Task StandaloneAuthority_RegistersAndPublishesTypedCapabilitiesWithoutAClient()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
        var id = Guid.NewGuid();

        using var registration = await client.PostAsJsonAsync("/registry/instances", Registration(id), KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
        var lease = await registration.Content.ReadFromJsonAsync<RegistryLease>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.IsType<RegistryLease>(lease).InstanceId);

        using var capabilities = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
        Assert.NotNull(capabilities.Headers.ETag);
        Assert.NotEqual("\"\"", capabilities.Headers.ETag.Tag);
        var published = await capabilities.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        var item = Assert.Single(Assert.IsType<RegistryDocument>(published).Services.SelectMany(service => service.Queryables));
        Assert.Equal("orders", item.Id);
        Assert.Equal("/queryable/orders/query", Assert.Single(item.Bindings).Path);
        Assert.Equal(RegistryContractNames.Version, published.Contract.Version);

        using var availability = await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, availability.StatusCode);
        var latest = await availability.Content.ReadFromJsonAsync<RegistryAvailabilityDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(Assert.IsType<RegistryAvailabilityDocument>(latest).Services).Availability.Status);
        Assert.Equal(RegistryContractNames.Version, latest.Contract.Version);
        Assert.True(latest.AvailabilityIntervalMilliseconds > 0);
        Assert.Equal(capabilities.Headers.ETag.Tag.Trim('"'), latest.CapabilitiesRevision);

        using var scope = app.Services.CreateScope();
        var health = await scope.ServiceProvider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(check => check.Tags.Contains("ready"), TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Healthy, health.Status);
        Assert.Contains("kaleido-registry-store", health.Entries.Keys);
        Assert.DoesNotContain("kaleido-registration", health.Entries.Keys);

        using var unrelated = await client.GetAsync("/ordinary", TestContext.Current.CancellationToken);
        Assert.Equal("host", await unrelated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(unrelated.Headers.Contains(KaleidoCorrelationHeaders.RequestId));
    }

    [Theory]
    [InlineData("/registry")]
    [InlineData("/registry/status")]
    [InlineData("/registry/availability")]
    [InlineData("/registry/capabilities")]
    public async Task RegistryGet_PinsTheSupportedContractAndRejectsAnUnknownVersion(string path)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var supported = new HttpRequestMessage(HttpMethod.Get, path);
        supported.Headers.TryAddWithoutValidation("X-Kaleido-Registry-Contract-Version", RegistryContractNames.Version);
        using var current = await client.SendAsync(supported, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);

        using var unsupported = new HttpRequestMessage(HttpMethod.Get, path);
        unsupported.Headers.TryAddWithoutValidation("X-Kaleido-Registry-Contract-Version", "2.0");
        using var refused = await client.SendAsync(unsupported, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotAcceptable, refused.StatusCode);
        var error = Assert.IsType<RegistryErrorResponse>(await refused.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(RegistryContractNames.Version, error.Contract.Version);
        Assert.Equal(RegistryErrorCodes.UnsupportedContractVersion, Assert.Single(error.Errors).Code);
    }

    [Theory]
    [InlineData("anonymous")]
    [InlineData("user")]
    [InlineData("user-with-registrant-role")]
    [InlineData("wrong-app")]
    [InlineData("reader-app")]
    [InlineData("missing-version")]
    public async Task Registration_RequiresTheOwnServiceApplicationAndAVersion(string caller)
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = Registration(Guid.NewGuid()) with { Service = new ServiceReference { Name = "catalog", Version = caller == "missing-version" ? string.Empty : "1" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        var token = caller switch
        {
            "anonymous" => null,
            "user" => TestTokenIssuer.User("alice", ["viewer"], app: "catalog-app"),
            "user-with-registrant-role" => TestTokenIssuer.User("alice", ["registrant", "Kaleido.Registrant.catalog"], app: "catalog-app"),
            "wrong-app" => TestTokenIssuer.App("other-app", ["registrant", "Kaleido.Registrant.other"]),
            "reader-app" => TestTokenIssuer.App("reader-app", ["registry-reader", "Kaleido.Registrant.catalog"]),
            "missing-version" => TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]),
            _ => throw new ArgumentOutOfRangeException(nameof(caller)),
        };
        if (token is not null)
        {
            request.Headers.Authorization = TestJwtAuthentication.Bearer(token);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var invalidVersion = caller == "missing-version";
        Assert.Equal(invalidVersion ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(invalidVersion ? RegistryErrorCodes.InvalidRegistration : RegistryErrorCodes.RegistrantNotAllowed,
            Assert.Single(Assert.IsType<RegistryErrorResponse>(error).Errors).Code);

        using var read = new HttpRequestMessage(HttpMethod.Get, "/registry/capabilities");
        read.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader", ["registry-reader"]));
        using var capabilities = await client.SendAsync(read, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
        var published = Assert.IsType<RegistryDocument>(await capabilities.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Empty(published.Services.SelectMany(service => service.Queryables));
    }

    [Fact]
    public async Task StandaloneAuthority_RegistrationAndRemovalInvalidateTheCachedView()
    {
        await using var app = await StartAsync(registryOptions: new KaleidoRegistryOptions
        {
            Cache = new KaleidoRegistryCacheOptions { ViewTtl = TimeSpan.FromHours(1) },
        });
        using var client = app.GetTestClient();
        using var before = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var empty = await before.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Empty(Assert.IsType<RegistryDocument>(empty).Services.SelectMany(service => service.Queryables));

        var id = Guid.NewGuid();
        using var registration = await client.PostAsJsonAsync("/registry/instances", Registration(id), KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
        using var after = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var published = await after.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("orders", Assert.Single(Assert.IsType<RegistryDocument>(published).Services.SelectMany(service => service.Queryables)).Id);

        using var beforeRemoval = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var status = await beforeRemoval.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.Single(Assert.Single(Assert.IsType<RegistryStatusDocument>(status).Services).Instances).InstanceId);
        using var removal = await client.DeleteAsync($"/registry/instances/{id:D}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        using var afterRemoval = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var noInstances = await afterRemoval.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Empty(Assert.IsType<RegistryStatusDocument>(noInstances).Services.SelectMany(x => x.Instances));
    }

    [Fact]
    public async Task FirstRegisteredServiceVersion_RemainsCurrentWhenAnotherVersionJoins()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var first = Registration(Guid.NewGuid());
        var second = Registration(Guid.NewGuid()) with
        {
            Service = new ServiceReference { Name = "catalog", Version = "2" },
            BuildVersion = "2.0.0-preview.1",
            Queryables = [Queryable("orders")],
        };
        using var firstResponse = await client.PostAsJsonAsync("/registry/instances", first, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        using var secondResponse = await client.PostAsJsonAsync("/registry/instances", second, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);

        using var statusResponse = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var status = Assert.IsType<RegistryStatusDocument>(await statusResponse.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal([("1", true), ("2", false)], status.Services.OrderBy(service => service.Service.Version, StringComparer.Ordinal).Select(service => (service.Service.Version, service.IsCurrent)));
        using var capabilitiesResponse = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var capabilities = Assert.IsType<RegistryDocument>(await capabilitiesResponse.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(["1", "2"], capabilities.Services.Select(service => service.Id.Version).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RollingBuild_WaitsToPublishANewQueryableUntilEveryReadyInstanceHasIt()
    {
        await using var app = await StartAsync(registryOptions: new KaleidoRegistryOptions
        {
            Cache = new KaleidoRegistryCacheOptions { ViewTtl = TimeSpan.FromHours(1) },
        });
        using var client = app.GetTestClient();
        var old = Registration(Guid.NewGuid());
        var next = Registration(Guid.NewGuid()) with
        {
            BuildVersion = "1.0.0-preview.617",
            Queryables = [.. old.Queryables, Queryable("returns")],
        };
        using var firstRegistration = await client.PostAsJsonAsync("/registry/instances", old, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        using var secondRegistration = await client.PostAsJsonAsync("/registry/instances", next, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstRegistration.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondRegistration.StatusCode);
        using var during = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var first = Assert.IsType<RegistryDocument>(await during.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal("orders", Assert.Single(first.Services.SelectMany(service => service.Queryables)).Id);
        using var status = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var instances = Assert.IsType<RegistryStatusDocument>(await status.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(2, Assert.Single(instances.Services).ReadyInstances);

        using var removed = await client.DeleteAsync($"/registry/instances/{old.InstanceId:D}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var after = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var published = Assert.IsType<RegistryDocument>(await after.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(["orders", "returns"], published.Services.SelectMany(service => service.Queryables).Select(item => item.Id).Order(StringComparer.Ordinal));
        Assert.NotEqual(during.Headers.ETag, after.Headers.ETag);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public async Task RegistryView_ExpiresAtTheConfiguredLifetime(long ticksFromExpiration, bool sameView)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        await using var app = await StartAsync(fakeTime: time, registryOptions: new KaleidoRegistryOptions
        {
            Cache = new KaleidoRegistryCacheOptions { ViewTtl = TimeSpan.FromSeconds(3) },
        });
        using var client = app.GetTestClient();
        using var registered = await client.PostAsJsonAsync("/registry/instances", Registration(Guid.NewGuid()), KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        using var firstResponse = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        var first = Assert.IsType<RegistryDocument>(await firstResponse.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));

        time.Advance(TimeSpan.FromSeconds(3) + TimeSpan.FromTicks(ticksFromExpiration));
        using var secondResponse = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var second = Assert.IsType<RegistryStatusDocument>(await secondResponse.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(sameView ? first.Snapshot.GeneratedAt : time.GetUtcNow(), second.Snapshot.GeneratedAt);
        Assert.Equal("orders", Assert.Single(first.Services.SelectMany(service => service.Queryables)).Id);
    }

    [Fact]
    public async Task CapabilityCache_RetainsAnImmutableBuildUntilItsOwnLifetime_ThenRetriesAfterAFailedRead()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        var build = "1.0.0-preview.616";
        var capabilities = new RegistryDocument
        {
            Contract = Contract(),
            Snapshot = new RegistrySnapshot { GeneratedAt = time.GetUtcNow() },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition { Id = Service(), Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported }, Queryables = [Queryable("orders")] }],
        };
        var contents = new RegistryStoreContents
        {
            Registrations = [new RegistryRegistrationRecord { ServiceName = "catalog", ServiceVersion = "1", BuildVersion = build, RegisteredUtc = time.GetUtcNow() }],
            Instances = [new RegistryInstanceRecord { InstanceId = Guid.NewGuid(), ServiceName = "catalog", ServiceVersion = "1", BuildVersion = build,
                RegisteredUtc = time.GetUtcNow(), LastHeartbeatUtc = time.GetUtcNow() }],
            CurrentVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["catalog"] = "1" },
            WatchResumedUtc = time.GetUtcNow(),
        };
        var failCapabilities = false;
        var store = new Mock<IKaleidoRegistryStore>();
        store.Setup(x => x.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(contents);
        store.Setup(x => x.TouchWatchAsync(It.IsAny<DateTimeOffset>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(time.GetUtcNow());
        store.Setup(x => x.GetCapabilitiesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string _, IReadOnlyCollection<string> _, CancellationToken _) => failCapabilities
                ? Task.FromException<IReadOnlyDictionary<string, RegistryDocument>>(new IOException("capabilities unavailable"))
                : Task.FromResult<IReadOnlyDictionary<string, RegistryDocument>>(new Dictionary<string, RegistryDocument> { [build] = capabilities }));
        await using var app = await StartAsync(fakeTime: time, overrideStore: store.Object, registryOptions: new KaleidoRegistryOptions
        {
            Cache = new KaleidoRegistryCacheOptions { ViewTtl = TimeSpan.FromSeconds(1), CapabilitiesTtl = TimeSpan.FromSeconds(4) },
        });
        using var client = app.GetTestClient();
        using var initialResponse = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, initialResponse.StatusCode);
        var initial = Assert.IsType<RegistryDocument>(await initialResponse.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal("orders", Assert.Single(initial.Services.SelectMany(service => service.Queryables)).Id);

        failCapabilities = true;
        time.Advance(TimeSpan.FromSeconds(4) - TimeSpan.FromTicks(1));
        using var cachedResponse = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, cachedResponse.StatusCode);
        var cached = Assert.IsType<RegistryDocument>(await cachedResponse.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(initial.Snapshot.Revision, cached.Snapshot.Revision);
        store.Verify(x => x.GetCapabilitiesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Once);

        time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        using var failedResponse = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, failedResponse.StatusCode);
        failCapabilities = false;
        using var recoveredResponse = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, recoveredResponse.StatusCode);
        var recovered = Assert.IsType<RegistryDocument>(await recoveredResponse.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(initial.Snapshot.Revision, recovered.Snapshot.Revision);
        store.Verify(x => x.GetCapabilitiesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task CapabilitiesAndAvailability_KeepTheirETagsWhenOnlyInstanceStatusChanges()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        await using var app = await StartAsync(fakeTime: time);
        using var client = app.GetTestClient();
        var first = Registration(Guid.NewGuid());
        var second = Registration(Guid.NewGuid());
        using var firstRegistration = await client.PostAsJsonAsync("/registry/instances", first, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstRegistration.StatusCode);
        using var capabilities = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        using var availability = await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        using var firstStatus = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        Assert.NotNull(capabilities.Headers.ETag);
        var published = Assert.IsType<RegistryDocument>(await capabilities.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(RegistryAvailabilityNames.NotReported, Assert.Single(published.Services).Availability.Status);
        Assert.NotNull(availability.Headers.ETag);
        Assert.NotNull(firstStatus.Headers.ETag);

        using var secondRegistration = await client.PostAsJsonAsync("/registry/instances", second, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, secondRegistration.StatusCode);
        using var sameAvailability = new HttpRequestMessage(HttpMethod.Get, "/registry/availability");
        sameAvailability.Headers.IfNoneMatch.Add(availability.Headers.ETag);
        using var unchangedAvailability = await client.SendAsync(sameAvailability, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchangedAvailability.StatusCode);
        using var status = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        Assert.NotEqual(firstStatus.Headers.ETag, status.Headers.ETag);
        var twoReady = Assert.Single(Assert.IsType<RegistryStatusDocument>(await status.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(2, twoReady.ReadyInstances);

        using var firstUnhealthy = await client.PutAsJsonAsync($"/registry/instances/{first.InstanceId:D}/heartbeat", new RegistryHeartbeat { Contract = Contract(), Healthy = false }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        using var secondUnhealthy = await client.PutAsJsonAsync($"/registry/instances/{second.InstanceId:D}/heartbeat", new RegistryHeartbeat { Contract = Contract(), Healthy = false }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstUnhealthy.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondUnhealthy.StatusCode);
        time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        using var sameCapabilities = new HttpRequestMessage(HttpMethod.Get, "/registry/capabilities");
        sameCapabilities.Headers.IfNoneMatch.Add(capabilities.Headers.ETag);
        using var unchangedCapabilities = await client.SendAsync(sameCapabilities, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchangedCapabilities.StatusCode);
        using var noLongerAvailable = await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, noLongerAvailable.StatusCode);
        var unavailable = Assert.Single(Assert.IsType<RegistryAvailabilityDocument>(await noLongerAvailable.Content.ReadFromJsonAsync<RegistryAvailabilityDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, unavailable.Availability.Status);
        Assert.NotEqual(availability.Headers.ETag, noLongerAvailable.Headers.ETag);
    }

    [Fact]
    public async Task HeartbeatExtendsARegistryLease_AndTheInstanceTurnsUnavailableAfterItExpires()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        await using var app = await StartAsync(fakeTime: time);
        using var client = app.GetTestClient();
        var registration = Registration(Guid.NewGuid());
        using var first = await client.PostAsJsonAsync("/registry/instances", registration, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var initialLease = Assert.IsType<RegistryLease>(await first.Content.ReadFromJsonAsync<RegistryLease>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(30), initialLease.LeaseUntilUtc);
        Assert.Equal(RegistryContractNames.Version, initialLease.Contract.Version);
        Assert.True(initialLease.HeartbeatIntervalMilliseconds > 0);

        time.Advance(TimeSpan.FromSeconds(25));
        using var heartbeat = await client.PutAsJsonAsync($"/registry/instances/{registration.InstanceId:D}/heartbeat", new RegistryHeartbeat { Contract = Contract(), Healthy = true },
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        var renewed = Assert.IsType<RegistryLease>(await heartbeat.Content.ReadFromJsonAsync<RegistryLease>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(30), renewed.LeaseUntilUtc);

        time.Advance(TimeSpan.FromSeconds(25));
        using var beforeExpiry = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var ready = Assert.Single(Assert.IsType<RegistryStatusDocument>(await beforeExpiry.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(RegistryAvailabilityNames.Available, ready.Availability.Status);
        Assert.Equal(1, ready.ReadyInstances);

        time.Advance(TimeSpan.FromSeconds(10));
        using var afterExpiry = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var unavailable = Assert.Single(Assert.IsType<RegistryStatusDocument>(await afterExpiry.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, unavailable.Availability.Status);
        Assert.Equal(0, unavailable.ReadyInstances);
        Assert.Equal(RegistryInstanceStateNames.NotReady, Assert.Single(unavailable.Instances).State);
        using var capabilities = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var published = Assert.IsType<RegistryDocument>(await capabilities.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal("orders", Assert.Single(published.Services.SelectMany(service => service.Queryables)).Id);
    }

    [Fact]
    public async Task StandaloneAuthority_HeartbeatsReportsStatusAndRemovesAnInstance()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var id = Guid.NewGuid();
        using var registered = await client.PostAsJsonAsync("/registry/instances", Registration(id), KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var heartbeat = await client.PutAsJsonAsync($"/registry/instances/{id:D}/heartbeat", new RegistryHeartbeat { Contract = Contract(), Healthy = false }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        var lease = await heartbeat.Content.ReadFromJsonAsync<RegistryLease>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.IsType<RegistryLease>(lease).InstanceId);

        using var status = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.NotNull(status.Headers.ETag);
        Assert.True(status.Headers.ETag.IsWeak);
        var document = await status.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        var service = Assert.Single(Assert.IsType<RegistryStatusDocument>(document).Services);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, service.Availability.Status);
        Assert.Equal(0, service.ReadyInstances);
        Assert.Equal(RegistryInstanceStateNames.NotReady, Assert.Single(service.Instances).State);

        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/registry/status");
        conditional.Headers.IfNoneMatch.Add(status.Headers.ETag);
        using var unchanged = await client.SendAsync(conditional, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);

        using var removed = await client.DeleteAsync($"/registry/instances/{id:D}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var unknown = await client.PutAsJsonAsync($"/registry/instances/{id:D}/heartbeat", new RegistryHeartbeat { Contract = Contract(), Healthy = true }, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var error = await unknown.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(RegistryErrorCodes.InstanceUnknown, Assert.Single(Assert.IsType<RegistryErrorResponse>(error).Errors).Code);
        using var unknownRemoval = await client.DeleteAsync($"/registry/instances/{Guid.NewGuid():D}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unknownRemoval.StatusCode);
        var removalError = await unknownRemoval.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(RegistryErrorCodes.InstanceUnknown, Assert.Single(Assert.IsType<RegistryErrorResponse>(removalError).Errors).Code);
    }

    [Theory]
    [InlineData("/catalog/2/queryable/orders/query")]
    [InlineData("https://other.test/catalog/1/queryable/orders/query")]
    [InlineData("/catalog/1/../other")]
    public async Task StandaloneAuthority_RefusesUnsafeOrWrongVersionBindings(string path)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var registration = Registration(Guid.NewGuid()) with
        {
            Queryables = [Queryable("orders") with { Bindings = [Binding(path)] }],
        };

        using var response = await client.PostAsJsonAsync("/registry/instances", registration, KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(RegistryErrorCodes.InvalidRegistration, Assert.Single(Assert.IsType<RegistryErrorResponse>(error).Errors).Code);
        using var capabilities = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var published = await capabilities.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Empty(Assert.IsType<RegistryDocument>(published).Services.SelectMany(service => service.Queryables));
    }

    [Theory]
    [InlineData("path")]
    [InlineData("method")]
    [InlineData("operation")]
    [InlineData("bindings")]
    [InlineData("views")]
    [InlineData("queryable")]
    [InlineData("queryables")]
    [InlineData("process-bindings")]
    public async Task StandaloneAuthority_RejectsExplicitlyNullBindingStructures(string member)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var body = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(Registration(Guid.NewGuid()), KaleidoJsonOptions.Options));
        var queryable = Assert.IsType<JsonObject>(body["queryables"]?[0]);
        var bindings = Assert.IsType<JsonArray>(queryable["bindings"]);
        var operation = Assert.IsType<JsonObject>(bindings[0]);
        switch (member)
        {
            case "path": operation["path"] = null; break;
            case "method": operation["method"] = null; break;
            case "operation": operation["operation"] = null; break;
            case "bindings": queryable["bindings"] = null; break;
            case "views": queryable["views"] = null; break;
            case "queryable": Assert.IsType<JsonArray>(body["queryables"])[0] = null; break;
            case "queryables": body["queryables"] = null; break;
            case "process-bindings":
                var process = Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(Process("catalog"), KaleidoJsonOptions.Options));
                process["bindings"] = null;
                body["processes"] = new JsonArray(process);
                break;
        }

        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/registry/instances", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(RegistryErrorCodes.InvalidRegistration, Assert.Single(Assert.IsType<RegistryErrorResponse>(error).Errors).Code);
    }

    [Fact]
    public async Task UnchangedCapabilityRead_UsesTheHttpEtagForConditionalRequests()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var registration = await client.PostAsJsonAsync("/registry/instances", Registration(Guid.NewGuid()), KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);

        using var first = await client.GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotNull(first.Headers.ETag);
        Assert.True(first.Headers.ETag.IsWeak);
        Assert.NotEqual("\"\"", first.Headers.ETag.Tag);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/registry/capabilities");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag);
        using var unchanged = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);

        using var strong = new HttpRequestMessage(HttpMethod.Get, "/registry/capabilities");
        strong.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(first.Headers.ETag.Tag));
        using var matched = await client.SendAsync(strong, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, matched.StatusCode);
    }

    [Fact]
    public async Task StrictPartialRead_StillReturns502WhenTheEtagMatches()
    {
        await using var app = await StartAsync(registryOptions: new KaleidoRegistryOptions
        {
            Expected = [new KaleidoRegistryExpectedService { ServiceName = "catalog", Versions = ["1"] }],
        });
        using var client = app.GetTestClient();

        using var first = await client.GetAsync("/registry?strict", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.NotNull(first.Headers.ETag);
        var partial = await first.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.True(Assert.IsType<RegistryDocument>(partial).Snapshot.Partial);
        var missing = Assert.Single(partial.Diagnostics.MissingServices);
        Assert.Equal(("catalog", "1", "expected"), (missing.Service.Name, missing.Service.Version, missing.Reason));

        using var strict = new HttpRequestMessage(HttpMethod.Get, "/registry?strict");
        strict.Headers.IfNoneMatch.Add(first.Headers.ETag);
        using var stillPartial = await client.SendAsync(strict, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadGateway, stillPartial.StatusCode);

        using var ordinary = new HttpRequestMessage(HttpMethod.Get, "/registry");
        ordinary.Headers.IfNoneMatch.Add(first.Headers.ETag);
        using var unchanged = await client.SendAsync(ordinary, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
    }

    [Theory]
    [InlineData("/registry/status", "viewer")]
    [InlineData("/registry/capabilities", "viewer")]
    [InlineData("/registry/availability", "viewer")]
    [InlineData("/registry/capabilities", "registry-reader")]
    public async Task RegistryReaderDocuments_RefuseAUserWithoutTheHostReaderPolicy(string path, string role)
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", [role]));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = Assert.IsType<RegistryErrorResponse>(await response.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(RegistryErrorCodes.ReaderNotAllowed, Assert.Single(error.Errors).Code);
    }

    [Fact]
    public async Task ARegistrantWithoutReaderPolicy_CannotReadUnfilteredAuthorityDocuments()
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/registry/capabilities");
        request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = Assert.IsType<RegistryErrorResponse>(await response.Content.ReadFromJsonAsync<RegistryErrorResponse>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(RegistryErrorCodes.ReaderNotAllowed, Assert.Single(error.Errors).Code);
    }

    [Fact]
    public async Task FilteredRegistry_NeverReusesAnotherCallersEtag()
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = Registration(Guid.NewGuid()) with
        {
            Queryables =
            [
                Queryable("public") with { Access = Anonymous() },
                Queryable("protected") with { Access = RestrictedRoles("radiology") },
                Queryable("unknown-policy") with { Access = RestrictedPolicy("unregistered-policy") },
            ],
        };

        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var reader = new HttpRequestMessage(HttpMethod.Get, "/registry");
        reader.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("reader-app", ["registry-reader"]));
        using var unfiltered = await client.SendAsync(reader, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, unfiltered.StatusCode);
        var complete = Assert.IsType<RegistryDocument>(await unfiltered.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal(["protected", "public", "unknown-policy"], complete.Services.SelectMany(service => service.Queryables).Select(item => item.Id).Order(StringComparer.Ordinal));

        using var privileged = new HttpRequestMessage(HttpMethod.Get, "/registry");
        privileged.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["radiology"]));
        using var visible = await client.SendAsync(privileged, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
        Assert.NotNull(visible.Headers.ETag);
        var full = await visible.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal(2, Assert.IsType<RegistryDocument>(full).Services.SelectMany(service => service.Queryables).Count());

        using var restricted = new HttpRequestMessage(HttpMethod.Get, "/registry");
        restricted.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        restricted.Headers.IfNoneMatch.Add(visible.Headers.ETag);
        using var limited = await client.SendAsync(restricted, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, limited.StatusCode);
        var filtered = await limited.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("public", Assert.Single(Assert.IsType<RegistryDocument>(filtered).Services.SelectMany(service => service.Queryables)).Id);
        Assert.NotEqual(visible.Headers.ETag, limited.Headers.ETag);
    }

    [Fact]
    public async Task FilteredRegistry_HidesUnauthorizedRelationshipsAndLookupsWithoutDroppingTheInput()
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var clerkAndAdmin = RestrictedRoles("vis-clerk", "vis-admin");
        var adminOnly = RestrictedRoles("vis-admin");
        var registration = Registration(Guid.NewGuid()) with
        {
            Queryables = [Queryable("PatientSource") with { Access = adminOnly, Bindings = [Binding("/queryable/patientsource/query")] }],
            Processes = [Process("catalog") with
            {
                Steps =
                [
                    Step("StartStep", clerkAndAdmin),
                    Step("AdminStep", adminOnly),
                    Step("ClerkStep", clerkAndAdmin) with
                    {
                        Availability = new StepAvailabilityDefinition { DependsOn = ["StartStep"], AvailableUntil = ["AdminStep"] },
                        Inputs = [new ValueDefinition
                        {
                            Id = "PatientId",
                            Presence = new PresenceDefinition { Required = false, Nullable = false },
                            Schema = new ValueSchema { Type = "string", Format = "uuid" },
                            ValueSource = new ValueSourceDefinition { Kind = "lookup", Lookup = new LookupSourceDefinition
                            { Service = Service(), Queryable = "PatientSource", ValueField = "Id", Group = "patient" } },
                        }],
                    },
                ],
            }],
        };
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        async Task<RegistryDocument> ForRoleAsync(string role)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/registry");
            request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", [role]));
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        }

        var clerk = await ForRoleAsync("vis-clerk");
        var admin = await ForRoleAsync("vis-admin");
        var clerkSteps = Assert.Single(clerk.Services.SelectMany(service => service.Processes)).Steps!;
        var clerkStep = Assert.Single(clerkSteps, step => step.Id == "ClerkStep");
        Assert.Equal("StartStep", Assert.Single(clerkStep.Availability.DependsOn));
        Assert.Empty(clerkStep.Availability.AvailableUntil);
        var input = Assert.Single(clerkStep.Inputs);
        Assert.Null(input.ValueSource);
        Assert.Equal("pro_not_permitted", input.Notice?.Code);
        Assert.DoesNotContain(clerkSteps, step => step.Id == "AdminStep");
        Assert.Empty(clerk.Services.SelectMany(service => service.Queryables));

        var adminStep = Assert.Single(Assert.Single(admin.Services.SelectMany(service => service.Processes)).Steps!, step => step.Id == "ClerkStep");
        Assert.Equal("AdminStep", Assert.Single(adminStep.Availability.AvailableUntil));
        Assert.Equal("PatientSource", Assert.Single(adminStep.Inputs).ValueSource?.Lookup.Queryable);
        Assert.Equal("PatientSource", Assert.Single(admin.Services.SelectMany(service => service.Queryables)).Id);
    }

    [Fact]
    public async Task AnonymousRegistryRead_AdvertisesOnlyAnonymousSteps_NotAuthenticatedSources()
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = Registration(Guid.NewGuid()) with
        {
            Processes = [Process("catalog") with { Steps = [Step("PublicStep", Anonymous()), Step("SecuredStep", RestrictedRoles("reviewer")), Step("AuthenticatedStep")] }],
            Queryables = [Queryable("securedsource") with { Access = RestrictedRoles("internal") }],
        };
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var response = await client.GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var visible = Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        var step = Assert.Single(Assert.Single(visible.Services.SelectMany(service => service.Processes)).Steps!);
        Assert.Equal("PublicStep", step.Id);
        Assert.Equal("anonymous", step.Access?.Mode);
        Assert.Empty(visible.Services.SelectMany(service => service.Queryables));
    }

    [Fact]
    public async Task ViewAuthorization_RetainsAVisibleViewWithoutExposingItsDeniedSourceBinding()
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = Registration(Guid.NewGuid()) with
        {
            Queryables = [Queryable("securedsource") with
            {
                Access = RestrictedRoles("internal"),
                Views =
                [
                    View("adminview", RestrictedRoles("admin")),
                    View("internalview", RestrictedRoles("internal", "admin")),
                ],
            }],
        };
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        async Task<RegistryDocument> ViewForAsync(string[] roles)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/registry");
            request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", roles));
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        }

        var viewer = await ViewForAsync(["viewer"]);
        var admin = await ViewForAsync(["admin"]);
        var internalCaller = await ViewForAsync(["internal"]);
        Assert.Empty(viewer.Services.SelectMany(service => service.Queryables));
        var adminSource = Assert.Single(admin.Services.SelectMany(service => service.Queryables));
        Assert.Empty(adminSource.Bindings);
        Assert.Equal(["adminview", "internalview"], adminSource.Views.Select(view => view.Id).Order(StringComparer.Ordinal));
        var internalSource = Assert.Single(internalCaller.Services.SelectMany(service => service.Queryables));
        Assert.Equal("/queryable/securedsource/query", Assert.Single(internalSource.Bindings).Path);
        Assert.Equal("internalview", Assert.Single(internalSource.Views).Id);
    }

    [Fact]
    public async Task BearerRolesAndHostAuthorizationHandler_FilterProcessDiscoveryPerCaller()
    {
        await using var app = await StartAsync(enforceAuthorization: true, superuserHandler: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = Registration(Guid.NewGuid()) with
        {
            Queryables = [],
            Processes = [Process("catalog") with { Steps = [Step("ReviewOrderStep", RestrictedRoles("reviewer")), Step("ClinicianStep", RestrictedPolicy("clinician-only")), Step("OpenStep")] }],
        };
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        async Task<(string[] Steps, string? Revision)> StepsForAsync(string user, string[] roles, bool appOnly = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/registry");
            request.Headers.Authorization = TestJwtAuthentication.Bearer(appOnly ? TestTokenIssuer.App(user, roles) : TestTokenIssuer.User(user, roles));
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var visible = Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
            return ([.. Assert.Single(visible.Services.SelectMany(service => service.Processes)).Steps!.Select(step => step.Id).Order(StringComparer.Ordinal)], visible.Snapshot.Revision);
        }

        var reviewer = await StepsForAsync("alice", ["reviewer"]);
        var viewer = await StepsForAsync("alice", ["viewer"]);
        var wrongCase = await StepsForAsync("alice", ["REVIEWER"]);
        var appOnly = await StepsForAsync("intake", ["reviewer"], appOnly: true);
        var clinician = await StepsForAsync("carol", ["clinician"]);
        var superuser = await StepsForAsync("root", ["superuser"]);
        Assert.Equal(["OpenStep", "ReviewOrderStep"], reviewer.Steps);
        Assert.Equal(["OpenStep"], viewer.Steps);
        Assert.Equal(viewer.Steps, wrongCase.Steps);
        Assert.Equal(viewer.Revision, wrongCase.Revision);
        Assert.Equal(reviewer.Steps, appOnly.Steps);
        Assert.NotEqual(reviewer.Revision, viewer.Revision);
        Assert.Equal(["ClinicianStep", "OpenStep"], clinician.Steps);
        Assert.Equal(["ClinicianStep", "OpenStep", "ReviewOrderStep"], superuser.Steps);
    }

    [Fact]
    public async Task ZeroTrustRegistry_HidesUndeclaredStepsEvenFromACallerWithAllDeclaredRoles()
    {
        await using var app = await StartAsync(enforceAuthorization: true, zeroTrust: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        var registration = Registration(Guid.NewGuid()) with
        {
            Queryables = [],
            Processes = [Process("catalog") with { Steps = [Step("DeclaredStep", RestrictedRoles("internal")), Step("UndeclaredStep")] }],
        };
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(registration, options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/registry");
        request.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("alice", ["internal", "clinician", "admin"]));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var visible = await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("DeclaredStep", Assert.Single(Assert.Single(Assert.IsType<RegistryDocument>(visible).Services.SelectMany(service => service.Processes)).Steps).Id);
    }

    [Fact]
    public async Task IdenticalFilteredViews_HaveDistinctValidatorsForDifferentAuthenticatedCallers()
    {
        await using var app = await StartAsync(enforceAuthorization: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/");
        using var publish = new HttpRequestMessage(HttpMethod.Post, "/registry/instances")
        {
            Content = JsonContent.Create(Registration(Guid.NewGuid()), options: KaleidoJsonOptions.Options),
        };
        publish.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.App("catalog-app", ["registrant", "Kaleido.Registrant.catalog"]));
        using var registered = await client.SendAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var bobRequest = new HttpRequestMessage(HttpMethod.Get, "/registry");
        bobRequest.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        using var bob = await client.SendAsync(bobRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, bob.StatusCode);
        Assert.NotNull(bob.Headers.ETag);
        var bobView = await bob.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("orders", Assert.Single(Assert.IsType<RegistryDocument>(bobView).Services.SelectMany(service => service.Queryables)).Id);

        using var carolRequest = new HttpRequestMessage(HttpMethod.Get, "/registry");
        carolRequest.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("carol"));
        carolRequest.Headers.IfNoneMatch.Add(bob.Headers.ETag);
        using var carol = await client.SendAsync(carolRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, carol.StatusCode);
        var carolView = await carol.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken);
        Assert.Equal("orders", Assert.Single(Assert.IsType<RegistryDocument>(carolView).Services.SelectMany(service => service.Queryables)).Id);
        Assert.NotEqual(bob.Headers.ETag, carol.Headers.ETag);

        using var sameCaller = new HttpRequestMessage(HttpMethod.Get, "/registry");
        sameCaller.Headers.Authorization = TestJwtAuthentication.Bearer(TestTokenIssuer.User("bob"));
        sameCaller.Headers.IfNoneMatch.Add(bob.Headers.ETag);
        using var unchanged = await client.SendAsync(sameCaller, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
    }

    private static RegistryContractDescriptor Contract() => new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static ServiceReference Service() => new() { Name = "catalog", Version = "1" };
    private static BindingDefinition Binding(string path) => new() { Operation = "query", Method = "POST", Path = path };
    private static QueryableDefinition Queryable(string id) => new() { Id = id, Bindings = [Binding($"/queryable/{id.ToLowerInvariant()}/query")] };
    private static QueryableViewDefinition View(string id, AccessDefinition access) => new()
    {
        Id = id,
        Access = access,
        Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "object" } },
        Bindings = [Binding($"/queryable/securedsource/{id}/query")],
    };
    private static ProcessDefinition Process(string id) => new() { Id = id };
    private static StepDefinition Step(string id, AccessDefinition? access = null) => new()
    {
        Id = id,
        Access = access,
        Availability = new StepAvailabilityDefinition(),
        Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
    };
    private static AccessDefinition Anonymous() => new() { Mode = "anonymous" };
    private static AccessDefinition RestrictedRoles(params string[] roles) => new() { Mode = "restricted", Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = roles }] };
    private static AccessDefinition RestrictedPolicy(string policy) => new() { Mode = "restricted", Requirements = [new AccessRequirement { Type = "policy-reference", Namespace = "catalog", Match = "all", Values = [policy] }] };
    private static RegistryRegistration Registration(Guid instanceId) => new()
    {
        Contract = Contract(),
        Service = Service(),
        BuildVersion = "1.0.0-preview.616",
        InstanceId = instanceId,
        Queryables = [Queryable("orders")],
    };

    private static async Task<WebApplication> StartAsync(bool enforceAuthorization = false, KaleidoRegistryOptions? registryOptions = null, bool zeroTrust = false,
        bool superuserHandler = false, FakeTimeProvider? fakeTime = null, IKaleidoRegistryStore? overrideStore = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = enforceAuthorization || zeroTrust ? Environments.Production : Environments.Development,
        });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (fakeTime is not null)
        {
            builder.Services.AddSingleton<TimeProvider>(fakeTime);
            builder.Services.Configure<MemoryCacheOptions>(options => options.Clock = new FakeRegistryClock(fakeTime));
        }
        if (enforceAuthorization)
        {
            builder.Services.AddTestJwtBearer();
            builder.Services.AddAuthorization(policies =>
            {
                policies.AddPolicy("registry-registrant", policy => policy.RequireClaim("client_id").RequireRole("registrant"));
                policies.AddPolicy("registry-reader", policy => policy.RequireClaim("client_id").RequireRole("registry-reader"));
                if (superuserHandler)
                {
                    policies.AddPolicy("clinician-only", policy => policy.RequireRole("clinician"));
                }
            });
            if (superuserHandler)
            {
                builder.Services.AddSingleton<IAuthorizationHandler, SuperuserRoleHandler>();
            }
        }

        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(RegistryHttpServerFunctionalTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = zeroTrust ? KaleidoAuthorizationMode.ZeroTrust : enforceAuthorization ? KaleidoAuthorizationMode.Authenticated : KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddControlRegistry(enforceAuthorization
                ? (registryOptions ?? new KaleidoRegistryOptions()) with { RegistrantPolicy = "registry-registrant", ReaderPolicy = "registry-reader" }
                : registryOptions)
            .AddInMemoryRegistryStore()
            .AddRegistryHttpServer();
        if (overrideStore is not null)
        {
            builder.Services.Replace(ServiceDescriptor.Singleton(overrideStore));
        }

        var app = builder.Build();
        if (enforceAuthorization)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        app.MapKaleidoControlRegistry();
        app.MapGet("/ordinary", () => Results.Text("host"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private sealed class FakeRegistryClock(FakeTimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    private sealed class SuperuserRoleHandler : AuthorizationHandler<RolesAuthorizationRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RolesAuthorizationRequirement requirement)
        {
            if (context.User.IsInRole("superuser") && requirement.AllowedRoles.Any(role => role is "reviewer" or "clinician"))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }
}

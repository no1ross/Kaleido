using System.Net;
using System.Net.Http.Json;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Hosting.AspNet;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Registry.IntegrationTests;

public sealed class RegistryPublicationIntegrationTests
{
    [Fact]
    public async Task QueryableHost_PublishesItsActualMappedHttpBinding_ThenDeregisters()
    {
        await using var authority = await StartAuthorityAsync();
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = await StartPublisherAsync(authority, registered);
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var response = await authority.GetTestClient().GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var catalog = Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal((RegistryContractNames.Registry, RegistryContractNames.Version), (catalog.Contract.Name, catalog.Contract.Version));
        Assert.False(catalog.Snapshot.Partial);
        Assert.Empty(catalog.Diagnostics.Errors);
        Assert.Empty(catalog.Diagnostics.MissingServices);
        var service = Assert.Single(catalog.Services);
        Assert.Equal(("catalog", "1"), (service.Id.Name, service.Id.Version));
        Assert.Empty(service.Processes);
        var source = Assert.Single(service.Queryables);
        Assert.Equal("CatalogSource", source.Id);
        Assert.Equal("Catalog entries", source.Description);
        var sourceBinding = Assert.Single(source.Bindings);
        Assert.Equal(("query", "POST", "/queryable/catalogsource/query"),
            (sourceBinding.Operation, sourceBinding.Method, sourceBinding.Path));
        var name = Assert.Single(source.Fields, field => field.Id == "name");
        Assert.Equal("The record's display name", name.Description);
        Assert.Equal([new ClassificationDefinition { Namespace = "Catalog", Code = "Personal" }], name.Classifications);
        Assert.NotNull(name.Capabilities?.Search);
        var amount = Assert.Single(source.Fields, field => field.Id == "amount");
        Assert.Equal(["equals", "greaterThanOrEqual", "lessThan", "between"], amount.Capabilities?.Filter?.Operators);
        Assert.NotNull(amount.Capabilities?.Sort);
        var region = Assert.Single(source.Fields, field => field.Id == "region");
        Assert.Null(region.Capabilities?.Filter);
        Assert.Null(region.Capabilities?.Sort);
        Assert.NotNull(region.Capabilities?.Search);
        Assert.Equal(3, source.Paging?.DefaultPageSize);
        Assert.Equal(10, source.Paging?.MaximumPageSize);
        var view = Assert.Single(source.Views);
        Assert.Equal("Catalog view", view.DisplayName);
        Assert.Equal("/queryable/catalogsource/catalogview/query", Assert.Single(view.Bindings).Path);
        var category = Assert.Single(view.Parameters);
        Assert.Equal("category", category.Id);
        Assert.True(category.Presence.Required);
        Assert.Equal("string", category.Schema.Type);
        Assert.NotNull(view.Result.ItemSchema.Properties);
        Assert.NotEmpty(view.Result.ItemSchema.Properties);
        Assert.Equal(2, view.Paging?.DefaultPageSize);
        Assert.Equal(4, view.Paging?.MaximumPageSize);

        using var mapped = await publisher.GetTestClient().GetAsync("/queryable/catalogsource/query", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, mapped.StatusCode);
        await publisher.StopAsync(TestContext.Current.CancellationToken);

        using var statusResponse = await authority.GetTestClient().GetAsync("/registry/status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
        var status = Assert.Single(Assert.IsType<RegistryStatusDocument>(await statusResponse.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(service.Id, status.Service);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, status.Availability.Status);
        Assert.Empty(status.Instances);
        using var availabilityResponse = await authority.GetTestClient().GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        var availability = Assert.Single(Assert.IsType<RegistryAvailabilityDocument>(await availabilityResponse.Content.ReadFromJsonAsync<RegistryAvailabilityDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(service.Id, availability.Service);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, availability.Availability.Status);
    }

    [Fact]
    public async Task ComposedPublisher_WithBaseUrlRegistersWithoutOutboundClients()
    {
        await using var authority = await StartAuthorityAsync();
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = await StartPublisherAsync(authority, registered, composed: true);
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        using var response = await authority.GetTestClient().GetAsync("/registry/capabilities", TestContext.Current.CancellationToken);
        var catalog = Assert.IsType<RegistryDocument>(await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken));
        Assert.Equal("catalog", Assert.Single(catalog.Services).Id.Name);
        await publisher.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AHeartbeatAfterTheAuthorityLosesAnInstance_ReRegistersTheRunningPublisher()
    {
        var time = new HeartbeatClock(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        await using var authority = await StartAuthorityAsync(time);
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reRegistered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = await StartPublisherAsync(authority, registered, time, reRegistered: reRegistered);
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await time.HeartbeatScheduled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var client = authority.GetTestClient();
        using var before = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var service = Assert.Single(Assert.IsType<RegistryStatusDocument>(await before.Content.ReadFromJsonAsync<RegistryStatusDocument>(
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        var instanceId = Assert.Single(service.Instances).InstanceId;

        using var removed = await client.DeleteAsync($"/registry/instances/{instanceId}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        for (var seconds = 0; seconds < 12 && !reRegistered.Task.IsCompleted; seconds++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        await reRegistered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var after = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var restored = Assert.Single(Assert.IsType<RegistryStatusDocument>(await after.Content.ReadFromJsonAsync<RegistryStatusDocument>(
            KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(instanceId, Assert.Single(restored.Instances).InstanceId);
        Assert.Equal(RegistryAvailabilityNames.Available, restored.Availability.Status);
        await publisher.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnUnhealthyPublisher_ReportsNotReadyOnItsNextAutonomousHeartbeat()
    {
        var time = new HeartbeatClock(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        await using var authority = await StartAuthorityAsync(time);
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartbeat = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readsDrained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var health = new LocalHealth { Healthy = false };
        await using var publisher = await StartPublisherAsync(authority, registered, time, health, heartbeat, refreshed, readsDrained);
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await WaitUntilReadyAsync(publisher);
        await time.HeartbeatScheduled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var client = authority.GetTestClient();
        using var before = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var available = Assert.Single(Assert.IsType<RegistryStatusDocument>(await before.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(RegistryAvailabilityNames.Available, available.Availability.Status);

        for (var seconds = 0; seconds < 12 && !heartbeat.Task.IsCompleted; seconds++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await readsDrained.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        using var after = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
        var unavailable = Assert.Single(Assert.IsType<RegistryStatusDocument>(await after.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, unavailable.Availability.Status);
        Assert.Equal(RegistryInstanceStateNames.NotReady, Assert.Single(unavailable.Instances).State);
        await publisher.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondParticipant_HydratesUnavailableAfterAHeartbeatOrStop(bool stopPublisher)
    {
        var time = new HeartbeatClock(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
        await using var authority = await StartAuthorityAsync(time);
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartbeat = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readsDrained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var health = new LocalHealth();
        await using var publisher = await StartPublisherAsync(authority, registered, time, health, heartbeat, refreshed, readsDrained);
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await WaitUntilReadyAsync(publisher);
        await time.HeartbeatScheduled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var updated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stored = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? expectedEtag = null;
        var readerClock = new ReaderClock(time.GetUtcNow());
        await using var consumer = BuildReader(authority, publisher, read, queryableClientFirst: false, readerClock,
            () => expectedEtag, updated, stored);
        await consumer.StartAsync(TestContext.Current.CancellationToken);
        await read.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await WaitUntilReadyAsync(consumer);
        await readerClock.FirstCheckScheduled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var client = authority.GetTestClient();
        if (stopPublisher)
        {
            await publisher.StopAsync(TestContext.Current.CancellationToken);
            using var status = await client.GetAsync("/registry/status", TestContext.Current.CancellationToken);
            var service = Assert.Single(Assert.IsType<RegistryStatusDocument>(await status.Content.ReadFromJsonAsync<RegistryStatusDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
            Assert.Empty(service.Instances);
        }
        else
        {
            health.Healthy = false;
            for (var seconds = 0; seconds < 12 && !heartbeat.Task.IsCompleted; seconds++)
            {
                time.Advance(TimeSpan.FromSeconds(1));
                await Task.Yield();
            }

            await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await readsDrained.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
        }

        using var availability = await client.GetAsync("/registry/availability", TestContext.Current.CancellationToken);
        var serviceAvailability = Assert.Single(Assert.IsType<RegistryAvailabilityDocument>(await availability.Content.ReadFromJsonAsync<RegistryAvailabilityDocument>(KaleidoJsonOptions.Options, TestContext.Current.CancellationToken)).Services);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, serviceAvailability.Availability.Status);
        expectedEtag = availability.Headers.ETag?.Tag;
        Assert.NotNull(expectedEtag);
        readerClock.Advance(TimeSpan.FromSeconds(10));
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await readerClock.SecondCheckScheduled.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        readerClock.Advance(TimeSpan.FromSeconds(10));
        await stored.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await consumer.StopAsync(TestContext.Current.CancellationToken);
        if (!stopPublisher)
        {
            await publisher.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HydratedReader_QueriesThePublishedQueryableHttpBinding(bool queryableClientFirst)
    {
        await using var authority = await StartAuthorityAsync();
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var publisher = await StartPublisherAsync(authority, registered);
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var consumer = BuildReader(authority, publisher, read, queryableClientFirst);
        using var scope = consumer.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>().GetClient("catalog");
        var unavailable = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            client.QuerySourceAsync<CatalogRecord>("CatalogSource", new QueryRequest(), TestContext.Current.CancellationToken));
        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, unavailable.Code);

        await consumer.StartAsync(TestContext.Current.CancellationToken);
        await read.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await WaitUntilReadyAsync(consumer);
        var result = await client.QuerySourceAsync<CatalogRecord>("CatalogSource", new QueryRequest(), TestContext.Current.CancellationToken);

        Assert.Equal("one", Assert.Single(result.Results).Name);
        await consumer.StopAsync(TestContext.Current.CancellationToken);
        await publisher.StopAsync(TestContext.Current.CancellationToken);
    }

    private static WebApplication BuildReader(WebApplication authority, WebApplication publisher, TaskCompletionSource<bool> read,
        bool queryableClientFirst, FakeTimeProvider? time = null, Func<string?>? expectedEtag = null,
        TaskCompletionSource<bool>? updated = null, TaskCompletionSource<bool>? stored = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (time is not null)
        {
            builder.Services.AddSingleton<TimeProvider>(time);
        }

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Client:BaseUrl"] = "https://localhost/",
        });
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(RegistryPublicationIntegrationTests).Assembly],
            TypeFilter = _ => false,
        });
        if (queryableClientFirst)
        {
            kaleido.AddQueryableHttpClient().AddRegistryHttpParticipation();
        }
        else
        {
            kaleido.AddRegistryHttpParticipation().AddQueryableHttpClient();
        }
        builder.Services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new ObserveReadHandler(read, expectedEtag, updated, stored)
            {
                InnerHandler = authority.GetTestServer().CreateHandler(),
            }));
        builder.Services.Configure<HttpClientFactoryOptions>("kaleido-queryable", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new AssertCatalogTargetHandler
            {
                InnerHandler = publisher.GetTestServer().CreateHandler(),
            }));
        return builder.Build();
    }

    private static async Task WaitUntilReadyAsync(WebApplication consumer)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var health = consumer.Services.GetRequiredService<HealthCheckService>();
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var report = await health.CheckHealthAsync(check => check.Name == "kaleido-registration", timeout.Token);
            if (report.Status == HealthStatus.Healthy)
            {
                return;
            }

            await Task.Yield();
        }
    }

    private static async Task<WebApplication> StartPublisherAsync(WebApplication authority, TaskCompletionSource<bool> registered,
        FakeTimeProvider? time = null, LocalHealth? health = null, TaskCompletionSource<bool>? heartbeat = null, TaskCompletionSource<bool>? refreshed = null,
        TaskCompletionSource<bool>? readsDrained = null, TaskCompletionSource<bool>? reRegistered = null, bool composed = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (time is not null)
        {
            builder.Services.AddSingleton<TimeProvider>(time);
        }

        if (health is not null)
        {
            builder.Services.AddHealthChecks().AddCheck("local", () => health.Healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy());
        }
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:Client:BaseUrl"] = "https://localhost/",
        });
        var outbox = new Mock<IKaleidoOutboxStore>();
        outbox.Setup(x => x.AddAsync(It.IsAny<IReadOnlyCollection<KaleidoOutboxEvent>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        builder.Services.AddSingleton(outbox.Object);
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "catalog",
            ServiceVersion = "1",
            Assemblies = [typeof(RegistryPublicationIntegrationTests).Assembly],
            TypeFilter = type => type == typeof(CatalogSource) || type == typeof(CatalogView),
        });
        if (composed)
        {
            kaleido.AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } });
        }
        else
        {
            kaleido.AddRegistryHttpParticipation()
                .AddEventing()
                .AddQueryable()
                .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.None })
                .AddHttp()
                .AddQueryableHttpBindings();
        }
        builder.Services.Configure<Microsoft.Extensions.Http.HttpClientFactoryOptions>("kaleido-registry", options =>
            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new ObserveRegistrationHandler(registered, heartbeat, refreshed, readsDrained, reRegistered)
            {
                InnerHandler = authority.GetTestServer().CreateHandler(),
            }));
        var app = builder.Build();
        if (composed)
        {
            app.MapKaleido();
        }
        else
        {
            app.MapQueryable();
        }

        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static async Task<WebApplication> StartAuthorityAsync(FakeTimeProvider? time = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        if (time is not null)
        {
            builder.Services.AddSingleton<TimeProvider>(time);
            builder.Services.Configure<MemoryCacheOptions>(options => options.Clock = new RegistryClock(time));
        }

        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(RegistryPublicationIntegrationTests).Assembly],
            TypeFilter = _ => false,
        })
            .AddCentralRegistry(
                serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None },
                registryOptions: new() { Cache = new KaleidoRegistryCacheOptions { ViewTtl = time is null ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(1) } })
            .AddInMemoryRegistryStore();
        var app = builder.Build();
        app.MapKaleido();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    [QuerySource(DisplayName = "Catalog", Description = "Catalog entries", DefaultSortField = nameof(CatalogRecord.Amount))]
    [Pageable(DefaultSize = 3, MaxSize = 10)]
    public sealed class CatalogSource : IQuerySource<CatalogRecord>
    {
        public IQueryable<CatalogRecord> CreateQuery(QueryExecutionContext executionContext) =>
            new[] { new CatalogRecord { Name = "one" } }.AsQueryable();
    }

    private static readonly DataClassification Personal = new("Catalog", "Personal");

    [AttributeUsage(AttributeTargets.Property)]
    private sealed class PersonalAttribute() : DataClassificationAttribute(Personal);

    public sealed class CatalogRecord : IQueryContext
    {
        [Personal]
        [Description("The record's display name")]
        [Searchable]
        [Sortable]
        public string Name { get; init; } = string.Empty;

        [Filterable(FilterOperator.Equals, FilterOperator.GreaterThanOrEqual, FilterOperator.LessThan, FilterOperator.Between)]
        [Sortable]
        public decimal Amount { get; init; }

        [Searchable]
        public string Region { get; init; } = string.Empty;
    }

    public sealed class CatalogViewParameters : IQueryParameters
    {
        [Required]
        [Description("Category for the catalog view")]
        public string Category { get; init; } = string.Empty;
    }

    public sealed class CatalogViewRecord
    {
        public string Name { get; init; } = string.Empty;
    }

    [QueryView(DisplayName = "Catalog view", Description = "Catalog names with a category parameter", DefaultSortField = nameof(CatalogRecord.Name))]
    [Pageable(DefaultSize = 2, MaxSize = 4)]
    public sealed class CatalogView : IQueryViewSource<CatalogSource, CatalogRecord, CatalogViewRecord, CatalogViewParameters>
    {
        public IQueryable<CatalogViewRecord> CreateView(IQueryable<CatalogRecord> query, QueryExecutionContext executionContext) =>
            query.Select(record => new CatalogViewRecord { Name = record.Name });
    }

    private sealed class ReaderClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource second = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int checks;
        public Task FirstCheckScheduled => first.Task;
        public Task SecondCheckScheduled => second.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (period == Timeout.InfiniteTimeSpan && dueTime == TimeSpan.FromSeconds(10))
            {
                if (Interlocked.Increment(ref checks) == 1)
                {
                    first.TrySetResult();
                }
                else
                {
                    second.TrySetResult();
                }
            }

            return timer;
        }
    }

    private sealed class HeartbeatClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly TaskCompletionSource scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task HeartbeatScheduled => scheduled.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (period == Timeout.InfiniteTimeSpan && dueTime >= TimeSpan.FromSeconds(9)
                && dueTime <= TimeSpan.FromSeconds(11) && dueTime != TimeSpan.FromSeconds(10))
            {
                scheduled.TrySetResult();
            }

            return timer;
        }
    }

    private sealed class LocalHealth
    {
        public bool Healthy { get; set; } = true;
    }

    private sealed class RegistryClock(FakeTimeProvider time) : ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    private sealed class AssertCatalogTargetHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/queryable/catalogsource/query", request.RequestUri?.AbsolutePath);
            Assert.Equal("catalog", Assert.Single(request.Headers.GetValues(KaleidoTargetHeaders.ServiceName)));
            Assert.Equal("1", Assert.Single(request.Headers.GetValues(KaleidoTargetHeaders.ServiceVersion)));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class ObserveReadHandler(TaskCompletionSource<bool> observed, Func<string?>? expectedEtag,
        TaskCompletionSource<bool>? updated, TaskCompletionSource<bool>? stored) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.Method == HttpMethod.Get
                && string.Equals(request.RequestUri?.AbsolutePath, "/registry/capabilities", StringComparison.Ordinal)
                && response.IsSuccessStatusCode)
            {
                observed.TrySetResult(true);
            }

            if (request.Method == HttpMethod.Get
                && string.Equals(request.RequestUri?.AbsolutePath, "/registry/availability", StringComparison.Ordinal)
                && expectedEtag?.Invoke() is { } expected)
            {
                if (response.IsSuccessStatusCode && response.Headers.ETag?.Tag == expected)
                {
                    updated?.TrySetResult(true);
                }

                if (request.Headers.IfNoneMatch.Any(tag => tag.Tag == expected))
                {
                    stored?.TrySetResult(true);
                }
            }

            return response;
        }
    }

    private sealed class ObserveRegistrationHandler(TaskCompletionSource<bool> observed, TaskCompletionSource<bool>? heartbeat,
        TaskCompletionSource<bool>? refreshed, TaskCompletionSource<bool>? readsDrained, TaskCompletionSource<bool>? reRegistered) : DelegatingHandler
    {
        private int inFlightReads;
        private int heartbeatSeen;
        private int registrations;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var documentRead = readsDrained is not null && request.Method == HttpMethod.Get
                && (request.RequestUri?.AbsolutePath is "/registry/availability" or "/registry/capabilities");
            if (documentRead)
            {
                Interlocked.Increment(ref inFlightReads);
            }

            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                if (request.Method == HttpMethod.Post
                    && string.Equals(request.RequestUri?.AbsolutePath, "/registry/instances", StringComparison.Ordinal)
                    && response.IsSuccessStatusCode)
                {
                    observed.TrySetResult(true);
                    if (Interlocked.Increment(ref registrations) == 2)
                    {
                        reRegistered?.TrySetResult(true);
                    }
                }

                if (request.Method == HttpMethod.Get
                    && string.Equals(request.RequestUri?.AbsolutePath, "/registry/capabilities", StringComparison.Ordinal)
                    && response.IsSuccessStatusCode)
                {
                    refreshed?.TrySetResult(true);
                }

                if (request.Method == HttpMethod.Put
                    && request.RequestUri?.AbsolutePath.EndsWith("/heartbeat", StringComparison.Ordinal) == true
                    && response.IsSuccessStatusCode)
                {
                    Volatile.Write(ref heartbeatSeen, 1);
                    if (Volatile.Read(ref inFlightReads) == 0)
                    {
                        readsDrained?.TrySetResult(true);
                    }

                    heartbeat?.TrySetResult(true);
                }

                return response;
            }
            finally
            {
                if (documentRead && Interlocked.Decrement(ref inFlightReads) == 0 && Volatile.Read(ref heartbeatSeen) == 1)
                {
                    readsDrained?.TrySetResult(true);
                }
            }
        }
    }
}

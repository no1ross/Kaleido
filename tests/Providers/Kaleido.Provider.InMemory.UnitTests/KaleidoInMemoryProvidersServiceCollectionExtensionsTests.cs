using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Kaleido.Provider.InMemory.UnitTests;

public sealed class KaleidoInMemoryProvidersServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private static IKaleidoBuilder NewBuilder(IServiceCollection? services = null) =>
        (services ?? new ServiceCollection()).AddKaleido(new ConfigurationBuilder().Build(), new()
        {
            ServiceName = "test-service",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoInMemoryProvidersServiceCollectionExtensionsTests).Assembly],
        });

    private static ServiceDescriptor Single<TService>(IServiceCollection services) =>
        Assert.Single(services, x => x.ServiceType == typeof(TService));

    [Fact]
    public void AddInMemoryProviders_RegistersAllStoreContractsAsSingletons()
    {
        var builder = NewBuilder();

        Assert.Same(builder, builder.AddInMemoryProviders());
        Assert.Equal(typeof(InMemoryProcessContextStore), Single<IProcessContextStore>(builder.Services).ImplementationType);
        Assert.Equal(typeof(InMemoryProcessIdempotencyStore), Single<IProcessIdempotencyStore>(builder.Services).ImplementationType);
        Assert.Equal(typeof(InMemoryKaleidoOutboxStore), Single<IKaleidoOutboxStore>(builder.Services).ImplementationType);
        Assert.All(builder.Services.Where(x => x.ServiceType == typeof(IProcessContextStore)
            || x.ServiceType == typeof(IProcessIdempotencyStore) || x.ServiceType == typeof(IKaleidoOutboxStore)),
            x => Assert.Equal(ServiceLifetime.Singleton, x.Lifetime));
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        Assert.Same(first.ServiceProvider.GetRequiredService<IProcessContextStore>(), second.ServiceProvider.GetRequiredService<IProcessContextStore>());
        Assert.Same(first.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>(), second.ServiceProvider.GetRequiredService<IProcessIdempotencyStore>());
        Assert.Same(first.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>(), second.ServiceProvider.GetRequiredService<IKaleidoOutboxStore>());
    }

    [Fact]
    public void AddInMemoryProviders_CalledTwice_RegistersOnlyOneOfEach()
    {
        var services = NewBuilder().AddInMemoryProviders().AddInMemoryProviders().Services;

        Single<IProcessContextStore>(services);
        Single<IProcessIdempotencyStore>(services);
        Single<IKaleidoOutboxStore>(services);
    }

    [Fact]
    public void AddInMemoryProviders_WithAChosenOutbox_FailsWithoutPartialRegistrations()
    {
        var services = new ServiceCollection();
        var store = Mock.Of<IKaleidoOutboxStore>();
        services.AddSingleton(store);

        var conflict = Assert.Throws<KaleidoConfigurationException>(() => NewBuilder(services).AddInMemoryProviders());

        Assert.Equal(ConfigurationErrorCodes.ConflictingOutbox, conflict.Code);
        Assert.Same(store, Single<IKaleidoOutboxStore>(services).ImplementationInstance);
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IProcessContextStore) || x.ServiceType == typeof(IProcessIdempotencyStore));
    }

    [Fact]
    public void AddInMemoryProviders_AfterDurableStoreChoices_ConflictsInEitherOrder()
    {
        var builder = NewBuilder()
            .AddContextStore<DurableContextStore>()
            .AddIdempotencyStore<DurableIdempotencyStore>()
            .AddOutboxStore<DurableOutboxStore>();

        var conflict = Assert.Throws<KaleidoConfigurationException>(builder.AddInMemoryProviders);

        Assert.Equal(ConfigurationErrorCodes.ConflictingStore, conflict.Code);
        Assert.Equal(typeof(DurableContextStore), Single<IProcessContextStore>(builder.Services).ImplementationType);
        Assert.Equal(typeof(DurableIdempotencyStore), Single<IProcessIdempotencyStore>(builder.Services).ImplementationType);
        Assert.Equal(typeof(DurableOutboxStore), Single<IKaleidoOutboxStore>(builder.Services).ImplementationType);
        Assert.All(builder.Services.Where(x => x.ServiceType == typeof(IProcessContextStore)
            || x.ServiceType == typeof(IProcessIdempotencyStore) || x.ServiceType == typeof(IKaleidoOutboxStore)),
            x => Assert.Equal(ServiceLifetime.Scoped, x.Lifetime));
    }

    [Fact]
    public void AddInMemoryProviders_BeforeDurableStoreChoices_ConflictsWithoutReplacingAnyMemoryStore()
    {
        var builder = NewBuilder().AddInMemoryProviders();

        Assert.Equal(ConfigurationErrorCodes.ConflictingStore,
            Assert.Throws<KaleidoConfigurationException>(builder.AddContextStore<DurableContextStore>).Code);
        Assert.Equal(ConfigurationErrorCodes.ConflictingStore,
            Assert.Throws<KaleidoConfigurationException>(builder.AddIdempotencyStore<DurableIdempotencyStore>).Code);
        Assert.Equal(ConfigurationErrorCodes.ConflictingOutbox,
            Assert.Throws<KaleidoConfigurationException>(builder.AddOutboxStore<DurableOutboxStore>).Code);
        Assert.Equal(typeof(InMemoryProcessContextStore), Single<IProcessContextStore>(builder.Services).ImplementationType);
        Assert.Equal(typeof(InMemoryProcessIdempotencyStore), Single<IProcessIdempotencyStore>(builder.Services).ImplementationType);
        Assert.Equal(typeof(InMemoryKaleidoOutboxStore), Single<IKaleidoOutboxStore>(builder.Services).ImplementationType);
        Assert.All(builder.Services.Where(x => x.ServiceType == typeof(IProcessContextStore)
            || x.ServiceType == typeof(IProcessIdempotencyStore) || x.ServiceType == typeof(IKaleidoOutboxStore)),
            x => Assert.Equal(ServiceLifetime.Singleton, x.Lifetime));
    }

    [Fact]
    public void AddInMemoryContextProvider_SelectsOnlyProcessState()
    {
        var builder = NewBuilder().AddInMemoryContextProvider();

        Assert.Equal(typeof(InMemoryProcessContextStore), Single<IProcessContextStore>(builder.Services).ImplementationType);
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IProcessIdempotencyStore) || x.ServiceType == typeof(IKaleidoOutboxStore));
        Assert.Equal(["kaleido-memory-context"], CheckNames(builder.Services));
    }

    [Fact]
    public void AddInMemoryIdempotencyProvider_SelectsOnlyServerAdmission()
    {
        var builder = NewBuilder().AddInMemoryIdempotencyProvider();

        Assert.Equal(typeof(InMemoryProcessIdempotencyStore), Single<IProcessIdempotencyStore>(builder.Services).ImplementationType);
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IProcessContextStore) || x.ServiceType == typeof(IKaleidoOutboxStore));
        Assert.Equal(["kaleido-memory-idempotency"], CheckNames(builder.Services));
    }

    [Fact]
    public void AddInMemoryOutboxProvider_SelectsOnlyEventingOutbox()
    {
        var builder = NewBuilder().AddInMemoryOutboxProvider();

        Assert.Equal(typeof(InMemoryKaleidoOutboxStore), Single<IKaleidoOutboxStore>(builder.Services).ImplementationType);
        Assert.DoesNotContain(builder.Services, x => x.ServiceType == typeof(IProcessContextStore) || x.ServiceType == typeof(IProcessIdempotencyStore));
        Assert.Equal(["kaleido-memory-outbox"], CheckNames(builder.Services));
    }

    [Fact]
    public void EachMemoryStore_AfterTheDurableChoice_RejectsTheSecondProvider()
    {
        var context = NewBuilder().AddContextStore<DurableContextStore>();
        var outbox = NewBuilder().AddOutboxStore<DurableOutboxStore>();
        var admission = NewBuilder().AddIdempotencyStore<DurableIdempotencyStore>();

        Assert.Equal(ConfigurationErrorCodes.ConflictingStore,
            Assert.Throws<KaleidoConfigurationException>(context.AddInMemoryContextProvider).Code);
        Assert.Equal(ConfigurationErrorCodes.ConflictingOutbox,
            Assert.Throws<KaleidoConfigurationException>(outbox.AddInMemoryOutboxProvider).Code);
        Assert.Equal(ConfigurationErrorCodes.ConflictingStore,
            Assert.Throws<KaleidoConfigurationException>(admission.AddInMemoryIdempotencyProvider).Code);
    }

    [Fact]
    public void MemoryChecks_OnlyExplicitlySelectedStores_AreRegisteredOnce()
    {
        var builder = NewBuilder();
        Assert.Empty(CheckNames(builder.Services));

        builder.AddInMemoryContextProvider().AddInMemoryContextProvider();
        Assert.Equal(["kaleido-memory-context"], CheckNames(builder.Services));

        builder.AddInMemoryProviders().AddInMemoryProviders().AddInMemoryOutboxProvider().AddInMemoryIdempotencyProvider();
        Assert.Equal(["kaleido-memory-context", "kaleido-memory-outbox", "kaleido-memory-idempotency"], CheckNames(builder.Services));
        using var provider = builder.Services.BuildServiceProvider();
        var memoryChecks = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(x => x.Name.StartsWith("kaleido-memory-", StringComparison.Ordinal));
        Assert.All(memoryChecks, check =>
        {
            Assert.Contains("ready", check.Tags);
            Assert.Equal(TimeSpan.FromSeconds(2), check.Timeout);
        });
    }

    [Fact]
    public void FailedAggregateSelection_DoesNotRegisterAnyMemoryChecks()
    {
        var builder = NewBuilder().AddOutboxStore<DurableOutboxStore>();

        Assert.Throws<KaleidoConfigurationException>(builder.AddInMemoryProviders);

        Assert.Empty(CheckNames(builder.Services));
    }

    private static string[] CheckNames(IServiceCollection services)
    {
        if (!services.Any(x => x.ImplementationInstance is MemoryHealthCheckSelection))
        {
            return [];
        }

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        return provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(x => x.Name.StartsWith("kaleido-memory-", StringComparison.Ordinal)).Select(x => x.Name).ToArray();
    }

    [Fact]
    public void AddInMemoryProviders_NullBuilder_Throws()
    {
        var method = Assert.IsAssignableFrom<MethodInfo>(typeof(KaleidoInMemoryProvidersServiceCollectionExtensions)
            .GetMethod(nameof(KaleidoInMemoryProvidersServiceCollectionExtensions.AddInMemoryProviders)));

        var exception = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [null]));

        Assert.IsType<ArgumentNullException>(exception.InnerException);
    }

    private sealed class DurableContextStore : IProcessContextStore
    {
        public Task<ProcessContext?> LoadAsync(ProcessKey key, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<ProcessContext> SaveAsync(ProcessContext context, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<int> PurgeEndedAsync(ProcessStoreScope scope, DateTimeOffset olderThanUtc, int maxCount, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class DurableIdempotencyStore : IProcessIdempotencyStore
    {
        public Task<IdempotencyRecord?> AdmitAsync(IdempotencyRecord admission, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<bool> CompleteAsync(IdempotencyRecord result, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<bool> ReleaseAsync(string key, Guid admissionId, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class DurableOutboxStore : IKaleidoOutboxStore
    {
        public Task AddAsync(IReadOnlyCollection<KaleidoOutboxEvent> events, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<KaleidoOutboxEvent>> ClaimEventsAsync(int maxCount, TimeSpan lease, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task CompleteEventAsync(Guid eventId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task FailEventAsync(Guid eventId, DateTimeOffset? retryAtUtc, string errorMessage, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task RecordRelayAsync(KaleidoOutboxRelay relay, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<KaleidoOutboxStatus> GetStatusAsync(DateTimeOffset now, int backlogMaxCount, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}

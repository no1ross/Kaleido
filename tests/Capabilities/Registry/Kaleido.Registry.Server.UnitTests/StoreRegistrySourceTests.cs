using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.DependencyInjection;
using static Kaleido.Registry.Server.UnitTests.RegistryTestData;

namespace Kaleido.Registry.Server.UnitTests;

public sealed class StoreRegistrySourceTests : SutFixture
{
    private static readonly KaleidoRegistryOptions Defaults = new();
    private static readonly DateTimeOffset Now = Start.AddHours(1);
    private readonly Mock<IKaleidoRegistryStore> store = new();
    private readonly Mock<IRegistryCache> cache = new();
    private readonly Dictionary<(string Service, string Version, string Build), RegistryDocument> capabilities = [];
    private readonly FakeTimeProvider time = new(Now);
    private RegistryStoreContents contents = new();
    private long generation;

    public StoreRegistrySourceTests()
    {
        store.Setup(x => x.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => contents);
        store.Setup(x => x.GetCapabilitiesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string service, string version, IReadOnlyCollection<string> builds, CancellationToken _) =>
                builds.Where(build => capabilities.ContainsKey((service, version, build)))
                    .ToDictionary(build => build, build => capabilities[(service, version, build)], StringComparer.Ordinal));
        cache.Setup(x => x.GetViewAsync(It.IsAny<Func<long, CancellationToken, Task<RegistryView>>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<long, CancellationToken, Task<RegistryView>> build, CancellationToken token) => build(Interlocked.Read(ref generation), token));
        cache.Setup(x => x.InvalidateViewAsync(It.IsAny<CancellationToken>())).Returns((CancellationToken _) =>
        {
            Interlocked.Increment(ref generation);
            return Task.CompletedTask;
        });
        cache.Setup(x => x.GetCapabilitiesAsync(It.IsAny<string>(), It.IsAny<Func<CancellationToken, Task<RegistryDocument>>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Func<CancellationToken, Task<RegistryDocument>> load, CancellationToken token) => load(token));
    }

    private StoreRegistrySource CreateSut(KaleidoRegistryOptions? options = null)
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(x => x.GetService(typeof(IKaleidoRegistryStore))).Returns(store.Object);
        var scope = new Mock<IServiceScope>();
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
        var factory = new Mock<IServiceScopeFactory>();
        factory.Setup(x => x.CreateScope()).Returns(scope.Object);
        return new StoreRegistrySource(factory.Object, cache.Object, options ?? Defaults, time);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private RegistryRegistrationRecord Stored(string service, string version, RegistryDocument published, DateTimeOffset? registered = null, bool addHttpRoute = true)
    {
        var build = $"1.0.0-preview.{capabilities.Count + 1}";
        var normalized = published with { Services = [.. published.Services.Select(x => x with { Id = new ServiceReference { Name = service, Version = version } })] };
        var bound = addHttpRoute ? normalized with
        {
            Services = [.. normalized.Services.Select(entry => entry with
            {
                Processes = [.. entry.Processes.Select(process => process with
                {
                    Bindings = process.Bindings.Count == 0 ? [Http("execute", "/processes/execute")] : process.Bindings,
                })],
                Queryables = [.. entry.Queryables.Select(queryable => queryable with
                {
                    Bindings = queryable.Bindings.Count == 0 ? [Http("query", "/queryable/query")] : queryable.Bindings,
                })],
            })],
        } : normalized;
        var (record, model) = Registration(service, version, bound, registered, build);
        capabilities[(service, version, build)] = model;
        return record;
    }

    private static BindingDefinition Http(string operation, string path) => new() { Operation = operation, Method = "POST", Path = path };

    private sealed record View(RegistryDocument Registry, RegistryStatusDocument Status)
    {
        public IReadOnlyList<ServiceDefinition> Published => Registry.Services;
        public IReadOnlyList<ProcessDefinition> Processes => [.. Published.SelectMany(x => x.Processes)];
        public IReadOnlyList<QueryableDefinition> Queryables => [.. Published.SelectMany(x => x.Queryables)];
        public IReadOnlyList<MissingServiceDefinition> Missing => Registry.Diagnostics.MissingServices;
        public IReadOnlyList<RegistryError> Errors => Registry.Diagnostics.Errors;
        public IReadOnlyList<RegistryServiceStatus> Services => Status.Services;
    }

    private async Task<View> ViewAsync(IEnumerable<RegistryRegistrationRecord> registrations, IEnumerable<RegistryInstanceRecord> instances, KaleidoRegistryOptions? options = null, params (string Service, string Version)[] current)
    {
        contents = new RegistryStoreContents
        {
            Registrations = [.. registrations],
            Instances = [.. instances],
            CurrentVersions = current.ToDictionary(x => x.Service, x => x.Version, StringComparer.OrdinalIgnoreCase),
        };
        var sut = CreateSut(options);
        return new View(await sut.GetAsync(Cancel), await sut.GetStatusAsync(Cancel));
    }

    [Fact]
    public async Task AReadyInstance_PublishesItsVersionsCapabilities_AndItsStatus()
    {
        var registration = Stored("radiology", "2026-11", Entry([ProcessorWith("radiology", "OrderScanStep")], [SourceWith("radiology", "ScanSource")]));
        var instance = Instance(registration, Now);
        var view = await ViewAsync([registration], [instance], current: ("radiology", "2026-11"));
        Assert.Equal(["OrderScanStep"], Assert.Single(view.Processes).Steps.Select(x => x.Id));
        Assert.Equal("ScanSource", Assert.Single(view.Queryables).Id);
        Assert.Equal("/processes/execute", Assert.Single(Assert.Single(view.Processes).Bindings).Path);
        var status = Assert.Single(view.Services);
        Assert.Equal(new ServiceReference { Name = "radiology", Version = "2026-11" }, status.Service);
        Assert.True(status.IsCurrent);
        Assert.Equal(RegistryAvailabilityNames.Available, status.Availability.Status);
        Assert.Equal(1, status.ReadyInstances);
        Assert.Equal(new RegistryInstanceStatus { InstanceId = instance.InstanceId, State = RegistryInstanceStateNames.Ready, LastHeartbeatUtc = Now }, Assert.Single(status.Instances));
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(view.Published).Availability.Status);
        Assert.Empty(view.Missing);
        Assert.Empty(view.Errors);
        Assert.Equal(RegistryContractNames.Version, view.Registry.Contract.Version);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task AnInstance_IsReadyAroundTheEndOfItsLease(long ticksPastTheLease, int ready)
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var status = Assert.Single((await ViewAsync([registration], [Instance(registration, Now - Defaults.Lease - TimeSpan.FromTicks(ticksPastTheLease))])).Services);
        Assert.Equal(ready, status.ReadyInstances);
        Assert.Equal(ready == 1 ? RegistryInstanceStateNames.Ready : RegistryInstanceStateNames.NotReady, Assert.Single(status.Instances).State);
    }

    [Fact]
    public async Task AVersionWithNoReadyInstance_KeepsItsCapabilities_Unavailable()
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var view = await ViewAsync([registration], [Instance(registration, Now, healthy: false)]);
        Assert.Single(view.Processes);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, Assert.Single(view.Services).Availability.Status);
    }

    [Fact]
    public async Task RegistrationsNoInstanceRuns_StayListed_Unavailable()
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var view = await ViewAsync([registration], []);
        Assert.Single(view.Processes);
        Assert.Empty(Assert.Single(view.Services).Instances);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, Assert.Single(view.Services).Availability.Status);
    }

    [Fact]
    public async Task DuringARollingDeployment_OnlyTheSharedCapabilities_ArePublished_AsTheOldestRevisionDefinesThem()
    {
        var old = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep", "CancelStep") with { Description = "old" }], [SourceWith("radiology", "ScanSource", "ScanCard", "OldView"), SourceWith("radiology", "Retired")]));
        var rolled = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep", "ReviewStep") with { Description = "new" }], [SourceWith("radiology", "ScanSource", "ScanCard"), SourceWith("radiology", "Added")]), Start.AddMinutes(5));
        var view = await ViewAsync([rolled, old], [Instance(old, Now), Instance(rolled, Now)]);
        var processor = Assert.Single(view.Processes);
        Assert.Equal("old", processor.Description);
        Assert.Equal(["OrderScanStep"], processor.Steps.Select(x => x.Id));
        Assert.Equal(["OrderScanStep"], processor.InitialSteps);
        var source = Assert.Single(view.Queryables);
        Assert.Equal("ScanSource", source.Id);
        Assert.Equal(["ScanCard"], source.Views.Select(x => x.Id));
    }

    [Fact]
    public async Task RollingDeployment_PrunesDanglingStepRelationships()
    {
        var oldProcess = ProcessorWith("radiology", "shared", "removed");
        oldProcess = oldProcess with { Steps = [oldProcess.Steps[0] with { Availability = new StepAvailabilityDefinition { DependsOn = ["removed"], AvailableAfter = ["removed"], AvailableUntil = ["removed"] } }, oldProcess.Steps[1]] };
        var old = Stored("radiology", "1", Entry([oldProcess], []));
        var next = Stored("radiology", "1", Entry([ProcessorWith("radiology", "shared")], []), Start.AddMinutes(5));
        var process = Assert.Single((await ViewAsync([old, next], [Instance(old, Now), Instance(next, Now)])).Processes);
        Assert.Equal(["shared"], process.InitialSteps);
        var availability = Assert.Single(process.Steps).Availability;
        Assert.Empty(availability.DependsOn);
        Assert.Empty(availability.AvailableAfter);
        Assert.Empty(availability.AvailableUntil);
    }

    [Fact]
    public async Task ARevisionNoReadyInstanceRuns_DoesNotNarrowThePublication()
    {
        var old = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep", "CancelStep")], []));
        var failed = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []), Start.AddMinutes(5));
        var view = await ViewAsync([old, failed], [Instance(old, Now), Instance(failed, Now, healthy: false)]);
        Assert.Equal(["CancelStep", "OrderScanStep"], Assert.Single(view.Processes).Steps.Select(x => x.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TwoVersions_AreEachListed_AndOnlyTheCurrentOneIsMarked()
    {
        var v1 = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var v2 = Stored("radiology", "2", Entry([ProcessorWith("radiology", "OrderScanStep", "ReviewStep")], [], version: "2"));
        var view = await ViewAsync([v1, v2], [Instance(v1, Now), Instance(v2, Now)], current: ("radiology", "1"));
        Assert.Equal(2, view.Processes.Count);
        Assert.Equal([("1", true), ("2", false)], view.Services.Select(x => (x.Service.Version, x.IsCurrent)));
    }

    [Fact]
    public async Task WhatIsExpectedOrLookedUp_AndNotRegistered_IsMissing()
    {
        var options = Defaults with { Expected = [new KaleidoRegistryExpectedService { ServiceName = "radiology", Versions = ["1", "2"] }] };
        var step = ProcessorWith("radiology", "OrderScanStep").Steps[0] with
        {
            Inputs = [new ValueDefinition { Id = "MemberId", Presence = new PresenceDefinition { Required = true, Nullable = false }, Schema = new ValueSchema { Type = "string" }, ValueSource = new ValueSourceDefinition { Kind = "lookup", Lookup = new LookupSourceDefinition { Service = new ServiceReference { Name = "member", Version = "1" }, Queryable = "MemberSource", ValueField = "Id", Group = "MemberId" } } }],
        };
        var process = ProcessorWith("radiology", "OrderScanStep") with { Steps = [step] };
        var registration = Stored("radiology", "1", Entry([process], []));
        var view = await ViewAsync([registration], [Instance(registration, Now)], options);
        Assert.Equal([("radiology", "2", "expected"), ("member", "1", "lookup")], view.Missing.Select(x => (x.Service.Name, x.Service.Version, x.Reason)));
        Assert.True(view.Registry.Snapshot.Partial);
    }

    [Fact]
    public async Task EachRevision_IsRequestedByItsCacheKey_EvenAfterARollback()
    {
        var sut = CreateSut();
        var v1 = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var v2 = Stored("radiology", "2", Entry([ProcessorWith("radiology", "ReviewStep")], [], version: "2"));
        contents = new() { Registrations = [v1], Instances = [Instance(v1, Now)] };
        await sut.GetAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = new() { Registrations = [v1, v2], Instances = [Instance(v1, Now), Instance(v2, Now)] };
        await sut.GetAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = new() { Registrations = [v2], Instances = [Instance(v2, Now)] };
        await sut.GetAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = new() { Registrations = [v1, v2], Instances = [Instance(v1, Now), Instance(v2, Now)] };
        var view = await sut.GetAsync(Cancel);
        cache.Verify(x => x.GetCapabilitiesAsync($"{v1.ServiceName}@{v1.ServiceVersion}@{v1.BuildVersion}", It.IsAny<Func<CancellationToken, Task<RegistryDocument>>>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        cache.Verify(x => x.GetCapabilitiesAsync($"{v2.ServiceName}@{v2.ServiceVersion}@{v2.BuildVersion}", It.IsAny<Func<CancellationToken, Task<RegistryDocument>>>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        Assert.Equal(2, view.Services.Count);
    }

    [Fact]
    public async Task OlderOverlappingBuild_CannotRegressTheCurrentSnapshotRevisions()
    {
        var old = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var added = Stored("radiology", "2", Entry([ProcessorWith("radiology", "ReviewStep")], [], version: "2"));
        var before = new RegistryStoreContents
        {
            Registrations = [old],
            Instances = [Instance(old, Now)],
            CurrentVersions = new Dictionary<string, string> { ["radiology"] = "1" },
        };
        var latest = new RegistryStoreContents
        {
            Registrations = [old, added],
            Instances = [Instance(old, Now), Instance(added, Now)],
            CurrentVersions = new Dictionary<string, string> { ["radiology"] = "2" },
        };
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<RegistryStoreContents>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        store.Setup(x => x.ReadAsync(It.IsAny<CancellationToken>())).Returns((CancellationToken _) =>
        {
            if (Interlocked.Increment(ref reads) != 1)
            {
                return Task.FromResult(latest);
            }

            firstRead.TrySetResult();
            return releaseFirst.Task;
        });
        var sut = CreateSut();

        var older = sut.GetAsync(Cancel);
        await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        await sut.RefreshAsync(Cancel);
        var current = await sut.GetAsync(Cancel);
        var currentCapabilities = await sut.GetCapabilitiesAsync(Cancel);
        var currentStatus = await sut.GetStatusAsync(Cancel);
        var currentAvailability = await sut.GetAvailabilityAsync(Cancel);
        releaseFirst.SetResult(before);
        await older.WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        var after = await sut.GetAsync(Cancel);
        var afterCapabilities = await sut.GetCapabilitiesAsync(Cancel);
        var afterStatus = await sut.GetStatusAsync(Cancel);
        var afterAvailability = await sut.GetAvailabilityAsync(Cancel);

        Assert.Equal(["1", "2"], after.Services.Select(service => service.Id.Version));
        Assert.Equal(current.Snapshot.Revision, after.Snapshot.Revision);
        Assert.Equal(currentCapabilities.Snapshot.Revision, afterCapabilities.Snapshot.Revision);
        Assert.Equal(currentStatus.Snapshot.Revision, afterStatus.Snapshot.Revision);
        Assert.Equal(currentAvailability.Snapshot.Revision, afterAvailability.Snapshot.Revision);
    }

    [Fact]
    public async Task ARevisionRemovedBetweenTheStoreReads_IsNotCachedOrPublished()
    {
        var sut = CreateSut();
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        contents = new() { Registrations = [registration], Instances = [Instance(registration, Now)] };
        capabilities.Remove((registration.ServiceName, registration.ServiceVersion, registration.BuildVersion));
        var registry = await sut.GetAsync(Cancel);
        Assert.Empty(Assert.Single(registry.Services).Processes);
        cache.Verify(x => x.GetCapabilitiesAsync($"{registration.ServiceName}@{registration.ServiceVersion}@{registration.BuildVersion}", It.IsAny<Func<CancellationToken, Task<RegistryDocument>>>(), Cancel), Times.Once);
    }

    [Fact]
    public async Task Refresh_InvalidatesTheMergedView()
    {
        await CreateSut().RefreshAsync(Cancel);
        cache.Verify(x => x.InvalidateViewAsync(Cancel), Times.Once);
        store.Verify(x => x.ReadAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheStatus_TracksInstancesWithoutComputingAnHttpRevision()
    {
        var sut = CreateSut();
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var instance = Instance(registration, Now);
        contents = new() { Registrations = [registration], Instances = [instance] };
        var first = await sut.GetStatusAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        var same = await sut.GetStatusAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = contents with { Instances = [instance, Instance(registration, Now)] };
        var changed = await sut.GetStatusAsync(Cancel);
        Assert.Equal((1, Now), (Assert.Single(first.Services).Instances.Count, first.Snapshot.GeneratedAt));
        Assert.Single(Assert.Single(same.Services).Instances);
        Assert.Equal(2, Assert.Single(changed.Services).Instances.Count);
        Assert.NotNull(first.Snapshot.Revision);
        Assert.Equal(first.Snapshot.Revision, same.Snapshot.Revision);
        Assert.NotEqual(first.Snapshot.Revision, changed.Snapshot.Revision);
    }

    [Fact]
    public async Task AStoredPublicationWithoutBindings_IsNotAvailableAndDoesNotInventHttp()
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []), addHttpRoute: false);
        var view = await ViewAsync([registration], [Instance(registration, Now)]);
        Assert.Empty(Assert.Single(view.Processes).Bindings);
        Assert.Equal(RegistryAvailabilityNames.Unavailable, Assert.Single(view.Services).Availability.Status);
    }

    [Fact]
    public async Task AnEmptyStore_PublishesNothing()
    {
        var view = await ViewAsync([], []);
        Assert.Empty(view.Processes);
        Assert.Empty(view.Services);
        store.Verify(x => x.GetCapabilitiesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheStatus_ReportsHeartbeatTimesWithoutChangingInstanceState()
    {
        var sut = CreateSut();
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var instance = Instance(registration, Now);
        contents = new() { Registrations = [registration], Instances = [instance] };
        var first = await sut.GetStatusAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = contents with { Instances = [instance with { LastHeartbeatUtc = Now + Defaults.Cache.ViewTtl }] };
        var later = await sut.GetStatusAsync(Cancel);
        Assert.Equal(Assert.Single(Assert.Single(first.Services).Instances).State, Assert.Single(Assert.Single(later.Services).Instances).State);
        Assert.Equal(Now + Defaults.Cache.ViewTtl, Assert.Single(Assert.Single(later.Services).Instances).LastHeartbeatUtc);
        Assert.Equal(first.Snapshot.Revision, later.Snapshot.Revision);
    }

    [Theory]
    [InlineData(2, 0, 0, RegistryAvailabilityNames.Available)]
    [InlineData(1, 1, 0, RegistryAvailabilityNames.Degraded)]
    [InlineData(1, 0, 1, RegistryAvailabilityNames.Degraded)]
    [InlineData(0, 1, 1, RegistryAvailabilityNames.Unknown)]
    [InlineData(0, 2, 0, RegistryAvailabilityNames.Unavailable)]
    public async Task AVersionsStatus_FollowsItsInstances(int ready, int notReady, int unknown, string expected)
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var resumed = Now - TimeSpan.FromSeconds(5);
        var instances = Enumerable.Range(0, ready).Select(_ => Instance(registration, Now))
            .Concat(Enumerable.Range(0, notReady).Select(_ => Instance(registration, Now, healthy: false)))
            .Concat(Enumerable.Range(0, unknown).Select(_ => Instance(registration, resumed - TimeSpan.FromMinutes(5))));
        contents = new() { Registrations = [registration], Instances = [.. instances], WatchResumedUtc = resumed };
        var status = Assert.Single((await CreateSut().GetStatusAsync(Cancel)).Services);
        Assert.Equal((expected, ready, unknown), (status.Availability.Status, status.ReadyInstances, status.UnknownInstances));
    }

    [Theory]
    [InlineData(-1, RegistryInstanceStateNames.Unknown)]
    [InlineData(0, RegistryInstanceStateNames.NotReady)]
    public async Task AnInstanceNotHeardFromSinceTheWatchResumed_IsUnknown_ForOneLease(long ticksFromTheLease, string expected)
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        var resumed = Now - Defaults.Lease - TimeSpan.FromTicks(ticksFromTheLease);
        var silent = Instance(registration, resumed - TimeSpan.FromTicks(1));
        var reported = Instance(registration, Now);
        contents = new() { Registrations = [registration], Instances = [silent, reported], WatchResumedUtc = resumed };
        var states = Assert.Single((await CreateSut().GetStatusAsync(Cancel)).Services).Instances.ToDictionary(x => x.InstanceId, x => x.State);
        Assert.Equal(expected, states[silent.InstanceId]);
        Assert.Equal(RegistryInstanceStateNames.Ready, states[reported.InstanceId]);
    }

    [Fact]
    public async Task AnUnknownInstance_TakesPartInTheRollingRule()
    {
        var old = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep", "CancelStep")], []));
        var rolled = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []), Start.AddMinutes(5));
        var resumed = Now - TimeSpan.FromSeconds(5);
        contents = new() { Registrations = [old, rolled], Instances = [Instance(old, Now), Instance(rolled, resumed - TimeSpan.FromMinutes(1))], WatchResumedUtc = resumed };
        var registry = await CreateSut().GetAsync(Cancel);
        Assert.Equal(["OrderScanStep"], Assert.Single(Assert.Single(registry.Services).Processes).Steps.Select(x => x.Id));
    }

    [Fact]
    public async Task TheRegistry_CarriesEachCapabilitysStatus_AndTheCapabilitiesDoNot()
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], [SourceWith("radiology", "ScanSource")]));
        var sut = CreateSut();
        contents = new() { Registrations = [registration], Instances = [Instance(registration, Now)] };
        var registry = await sut.GetAsync(Cancel);
        var published = await sut.GetCapabilitiesAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = contents with { Instances = [Instance(registration, Now, healthy: false)] };
        var afterAFailure = await sut.GetCapabilitiesAsync(Cancel);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(registry.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.NotReported, Assert.Single(published.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.NotReported, Assert.Single(afterAFailure.Services).Availability.Status);
        Assert.Equal(published.Snapshot.Revision, afterAFailure.Snapshot.Revision);
    }

    [Fact]
    public async Task RollingDeployment_AdvertisesOnlyHttpBindingsEveryLiveRevisionSupports()
    {
        var sut = CreateSut();
        var older = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep") with { Bindings = [Http("execute", "/processes/execute")] }], []), Start);
        var newer = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep") with { Bindings = [Http("execute", "/processes/execute"), Http("state", "/processes/state")] }], []), Start.AddMinutes(1));
        contents = new() { Registrations = [newer, older], Instances = [Instance(older, Now), Instance(newer, Now)] };
        var during = await sut.GetAvailabilityAsync(Cancel);
        var duringBindings = Assert.Single(Assert.Single((await sut.GetCapabilitiesAsync(Cancel)).Services).Processes).Bindings;
        time.Advance(Defaults.Cache.ViewTtl);
        contents = contents with { Instances = [Instance(newer, time.GetUtcNow())] };
        var completed = await sut.GetAvailabilityAsync(Cancel);
        Assert.Equal(["execute"], duringBindings.Select(x => x.Operation));
        Assert.Equal(["execute", "state"], Assert.Single(Assert.Single((await sut.GetCapabilitiesAsync(Cancel)).Services).Processes).Bindings.Select(x => x.Operation));
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(during.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(completed.Services).Availability.Status);
        Assert.NotEqual(during.Snapshot.Revision, completed.Snapshot.Revision);
    }

    [Fact]
    public async Task AnHttpBindingChange_AppearsInTheAvailabilityStatusAndRegistry()
    {
        var sut = CreateSut();
        var first = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep") with { Bindings = [Http("execute", "/processes/execute")] }], []));
        contents = new() { Registrations = [first], Instances = [Instance(first, Now)] };
        var before = await sut.GetAvailabilityAsync(Cancel);
        var beforeStatus = await sut.GetStatusAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        var next = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep") with { Bindings = [Http("execute", "/processes/execute"), Http("state", "/processes/state")] }], []));
        contents = contents with { Registrations = [next], Instances = [Instance(next, time.GetUtcNow())] };
        var after = await sut.GetAvailabilityAsync(Cancel);
        var afterStatus = await sut.GetStatusAsync(Cancel);
        var registry = await sut.GetAsync(Cancel);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(before.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(beforeStatus.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(after.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(afterStatus.Services).Availability.Status);
        Assert.Equal(["execute", "state"], Assert.Single(Assert.Single(registry.Services).Processes).Bindings.Select(x => x.Operation));
        Assert.NotEqual(before.CapabilitiesRevision, after.CapabilitiesRevision);
        Assert.NotEqual(before.Snapshot.Revision, after.Snapshot.Revision);
        Assert.NotEqual(beforeStatus.Snapshot.Revision, afterStatus.Snapshot.Revision);
    }

    [Fact]
    public async Task TheAvailability_TracksVersionStatusNotInstanceCount()
    {
        var sut = CreateSut();
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        contents = new() { Registrations = [registration], Instances = [Instance(registration, Now)], CurrentVersions = new Dictionary<string, string> { ["radiology"] = "1" } };
        var first = await sut.GetAvailabilityAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = contents with { Instances = [.. contents.Instances, Instance(registration, Now)] };
        var another = await sut.GetAvailabilityAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        contents = contents with { Instances = [.. contents.Instances, Instance(registration, Now, healthy: false)] };
        var degraded = await sut.GetAvailabilityAsync(Cancel);
        var service = Assert.Single(first.Services);
        Assert.Equal("radiology", service.Service.Name);
        Assert.True(service.IsCurrent);
        Assert.Equal(RegistryAvailabilityNames.Available, service.Availability.Status);
        Assert.Equal(service.Availability.Status, Assert.Single(another.Services).Availability.Status);
        Assert.Equal(RegistryAvailabilityNames.Degraded, Assert.Single(degraded.Services).Availability.Status);
        Assert.Equal(first.Snapshot.Revision, another.Snapshot.Revision);
        Assert.NotEqual(first.Snapshot.Revision, degraded.Snapshot.Revision);
    }

    [Fact]
    public async Task TheAvailability_CarriesThePaceWhileNewBuildCapabilitiesArePublished()
    {
        var sut = CreateSut();
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        contents = new() { Registrations = [registration], Instances = [Instance(registration, Now)] };
        var standard = await sut.GetAvailabilityAsync(Cancel);
        var slower = await CreateSut(Defaults with { HeartbeatInterval = TimeSpan.FromSeconds(20) }).GetAvailabilityAsync(Cancel);
        time.Advance(Defaults.Cache.ViewTtl);
        var rebuilt = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep", "CancelScanStep")], []));
        contents = contents with { Registrations = [rebuilt], Instances = [Instance(rebuilt, Now)] };
        var after = await sut.GetAvailabilityAsync(Cancel);
        Assert.Equal((long)Defaults.HeartbeatInterval.TotalMilliseconds, standard.AvailabilityIntervalMilliseconds);
        Assert.Equal(20000, slower.AvailabilityIntervalMilliseconds);
        Assert.Equal(["OrderScanStep", "CancelScanStep"], Assert.Single(Assert.Single((await sut.GetCapabilitiesAsync(Cancel)).Services).Processes).Steps.Select(x => x.Id));
        Assert.Equal((await sut.GetCapabilitiesAsync(Cancel)).Snapshot.Revision, after.CapabilitiesRevision);
        Assert.NotEqual(standard.CapabilitiesRevision, after.CapabilitiesRevision);
        Assert.NotEqual(standard.Snapshot.Revision, slower.Snapshot.Revision);
        Assert.Equal(standard.Services.Select(x => (x.Service, x.IsCurrent, x.Availability.Status)), after.Services.Select(x => (x.Service, x.IsCurrent, x.Availability.Status)));
    }

    [Fact]
    public async Task TheRegistry_ComposesCapabilityStatusWithASharedSnapshotVersion()
    {
        var registration = Stored("radiology", "1", Entry([ProcessorWith("radiology", "OrderScanStep")], []));
        contents = new() { Registrations = [registration], Instances = [Instance(registration, Now)] };
        var registry = await CreateSut().GetAsync(Cancel);
        Assert.Equal(RegistryAvailabilityNames.Available, Assert.Single(registry.Services).Availability.Status);
        Assert.NotNull(registry.Snapshot.Revision);
        Assert.Equal(Now, registry.Snapshot.GeneratedAt);
    }
}

using System.Globalization;
using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Server;

internal interface IRegistryStatusReader
{
    Task<RegistryStatusDocument> GetStatusAsync(CancellationToken cancellationToken);

    Task<RegistryDocument> GetCapabilitiesAsync(CancellationToken cancellationToken);
}

internal interface IRegistryHealthView
{
    Task<RegistryView> GetHealthViewAsync(CancellationToken cancellationToken);
}

internal sealed class StoreRegistrySource(
    IServiceScopeFactory scopeFactory,
    IRegistryCache cache,
    KaleidoRegistryOptions options,
    TimeProvider time)
    : IKaleidoRegistrySource, IRegistryStatusReader, IRegistryHealthView
{
    private readonly Lock _versionGate = new();
    private string[] _capabilityKey = [];
    private string[] _statusKey = [];
    private string[] _availabilityKey = [];
    private string[] _registryKey = [];
    private string _capabilityVersion = Guid.NewGuid().ToString("N");
    private string _statusVersion = Guid.NewGuid().ToString("N");
    private string _availabilityVersion = Guid.NewGuid().ToString("N");
    private string _registryVersion = Guid.NewGuid().ToString("N");
    private long _publishedGeneration = -1;
    private RegistryView? _publishedView;

    public async Task<RegistryDocument> GetAsync(CancellationToken cancellationToken) =>
        (await ViewAsync(cancellationToken)).Contents;

    public async Task<RegistryDocument> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        (await ViewAsync(cancellationToken)).Capabilities;

    public async Task<RegistryStatusDocument> GetStatusAsync(CancellationToken cancellationToken) =>
        (await ViewAsync(cancellationToken)).Status;

    public async Task<RegistryAvailabilityDocument> GetAvailabilityAsync(CancellationToken cancellationToken) =>
        (await ViewAsync(cancellationToken)).Availability;

    public Task RefreshAsync(CancellationToken cancellationToken) => cache.InvalidateViewAsync(cancellationToken);

    public Task<RegistryView> GetHealthViewAsync(CancellationToken cancellationToken) => ViewAsync(cancellationToken);

    private Task<RegistryView> ViewAsync(CancellationToken cancellationToken) => cache.GetViewAsync(BuildAsync, cancellationToken);

    private async Task<RegistryView> BuildAsync(long generation, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryStore>();
        var contents = await store.ReadAsync(cancellationToken);
        var published = await LoadCapabilitiesAsync(store, contents, cancellationToken);

        var now = time.GetUtcNow();
        var (capabilities, statuses) = Build(contents, now, published);
        lock (_versionGate)
        {
            if (_publishedView is { } current && generation < _publishedGeneration)
            {
                return current;
            }

            var capabilitiesVersion = Version(ref _capabilityKey, ref _capabilityVersion, CapabilityKey(contents, now));
            var statusVersion = Version(ref _statusKey, ref _statusVersion, StatusKey(statuses, includeInstances: true));
            var availabilityVersion = Version(ref _availabilityKey, ref _availabilityVersion,
                [capabilitiesVersion, options.HeartbeatInterval.Ticks.ToString(CultureInfo.InvariantCulture), .. StatusKey(statuses, includeInstances: false)]);
            var registryVersion = Version(ref _registryKey, ref _registryVersion, [capabilitiesVersion, availabilityVersion]);
            var revisioned = capabilities with { Snapshot = capabilities.Snapshot with { Revision = capabilitiesVersion } };
            var status = new RegistryStatusDocument { Contract = Contract(), Services = statuses, Snapshot = new RegistrySnapshot { GeneratedAt = now, Revision = statusVersion } };
            List<RegistryServiceAvailability> versions = [.. statuses.Select(x => new RegistryServiceAvailability
            {
                Service = x.Service, IsCurrent = x.IsCurrent, Availability = x.Availability,
            })];
            var availability = new RegistryAvailabilityDocument
            {
                Contract = Contract(),
                Services = versions,
                AvailabilityIntervalMilliseconds = (long)options.HeartbeatInterval.TotalMilliseconds,
                CapabilitiesRevision = capabilitiesVersion,
                Snapshot = new RegistrySnapshot { GeneratedAt = now, Revision = availabilityVersion },
            };

            var combined = revisioned.WithAvailability(availability);
            var view = new RegistryView(revisioned,
                combined with { Snapshot = combined.Snapshot with { Revision = registryVersion } },
                status, availability);
            _publishedGeneration = generation;
            _publishedView = view;
            return view;
        }
    }

    private static RegistryContractDescriptor Contract() => new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };

    // A published build is immutable: its cached model stays valid when an instance stops or a version rolls back.
    private async Task<IReadOnlyDictionary<(string Service, string Version, string Build), RegistryDocument>> LoadCapabilitiesAsync(IKaleidoRegistryStore store, RegistryStoreContents contents, CancellationToken cancellationToken)
    {
        var published = new Dictionary<(string Service, string Version, string Build), RegistryDocument>();
        foreach (var registration in contents.Registrations.DistinctBy(x => (x.ServiceName, x.ServiceVersion, x.BuildVersion)))
        {
            try
            {
                var key = (registration.ServiceName, registration.ServiceVersion, registration.BuildVersion);
                var cacheKey = $"{key.ServiceName}@{key.ServiceVersion}@{key.BuildVersion}";
                published[key] = await cache.GetCapabilitiesAsync(cacheKey, async token =>
                {
                    var stored = await store.GetCapabilitiesAsync(key.ServiceName, key.ServiceVersion, [key.BuildVersion], token);
                    return stored[key.BuildVersion];
                }, cancellationToken);
            }
            catch (KeyNotFoundException)
            {
                continue;
            }
        }

        return published;
    }

    private (RegistryDocument Registry, List<RegistryServiceStatus> Statuses) Build(RegistryStoreContents contents, DateTimeOffset now, IReadOnlyDictionary<(string Service, string Version, string Build), RegistryDocument> published)
    {
        var versions = contents.Registrations.Select(x => (x.ServiceName, x.ServiceVersion))
            .Concat(contents.Instances.Select(x => (x.ServiceName, x.ServiceVersion)))
            .DistinctBy(x => $"{x.ServiceName.ToLowerInvariant()}/{x.ServiceVersion}", StringComparer.Ordinal)
            .OrderBy(x => x.ServiceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ServiceVersion, StringComparer.Ordinal)
            .ToList();

        var services = new List<ServiceDefinition>();
        var statuses = new List<RegistryServiceStatus>();

        foreach (var (service, version) in versions)
        {
            var instances = contents.Instances
                .Where(x => Is(x.ServiceName, x.ServiceVersion, service, version))
                .Select(x => (Record: x, State: StateOf(x, now, contents.WatchResumedUtc)))
                .ToList();
            var live = instances.Where(x => !string.Equals(x.State, RegistryInstanceStateNames.NotReady, StringComparison.Ordinal)).Select(x => x.Record).ToList();
            var shared = Published(contents.Registrations.Where(x => Is(x.ServiceName, x.ServiceVersion, service, version)), live.Count > 0 ? live : [.. instances.Select(x => x.Record)], published, service, version);
            var publishedService = shared.Services.Single();
            var status = StatusOf(service, version, instances, contents.CurrentVersions, publishedService);
            services.Add(publishedService);
            statuses.Add(status);
        }

        var missing = Missing(versions, services);
        return (new RegistryDocument
        {
            Contract = Contract(),
            Snapshot = new RegistrySnapshot { GeneratedAt = now, Partial = missing.Count > 0 },
            Services = services,
            Diagnostics = new RegistryDiagnostics { MissingServices = missing },
        }, statuses);
    }

    private string StateOf(RegistryInstanceRecord instance, DateTimeOffset now, DateTimeOffset? resumed) =>
        resumed is { } since && instance.LastHeartbeatUtc < since && now < since + options.Lease
            ? RegistryInstanceStateNames.Unknown
            : instance.Healthy && now - instance.LastHeartbeatUtc <= options.Lease
                ? RegistryInstanceStateNames.Ready
                : RegistryInstanceStateNames.NotReady;

    private static RegistryServiceStatus StatusOf(string service, string version, List<(RegistryInstanceRecord Record, string State)> instances, IReadOnlyDictionary<string, string> currentVersions, ServiceDefinition publication)
    {
        var ready = instances.Count(x => string.Equals(x.State, RegistryInstanceStateNames.Ready, StringComparison.Ordinal));
        var unknown = instances.Count(x => string.Equals(x.State, RegistryInstanceStateNames.Unknown, StringComparison.Ordinal));

        return new RegistryServiceStatus
        {
            Service = new ServiceReference { Name = service, Version = version },
            IsCurrent = currentVersions.TryGetValue(service, out var current) && string.Equals(current, version, StringComparison.Ordinal),
            Availability = new AvailabilityDefinition
            {
                Status = instances.Count == 0 || !HasCallableBindings(publication) ? RegistryAvailabilityNames.Unavailable
                : ready == instances.Count ? RegistryAvailabilityNames.Available
                : ready > 0 ? RegistryAvailabilityNames.Degraded
                : unknown > 0 ? RegistryAvailabilityNames.Unknown
                : RegistryAvailabilityNames.Unavailable,
            },
            ReadyInstances = ready,
            UnknownInstances = unknown,
            Instances = [.. instances.OrderBy(x => x.Record.InstanceId)
                .Select(x => new RegistryInstanceStatus { InstanceId = x.Record.InstanceId, State = x.State, LastHeartbeatUtc = x.Record.LastHeartbeatUtc })],
        };
    }

    private static bool HasCallableBindings(ServiceDefinition service) =>
        service.Processes.Any(process => process.Bindings.Count > 0 || process.Steps.Any(step => step.Bindings.Count > 0))
        || service.Queryables.Any(queryable => queryable.Bindings.Count > 0 || queryable.Views.Any(view => view.Bindings.Count > 0));

    private static RegistryDocument Published(IEnumerable<RegistryRegistrationRecord> registrations, List<RegistryInstanceRecord> instances, IReadOnlyDictionary<(string Service, string Version, string Build), RegistryDocument> capabilities, string service, string version)
    {
        var running = instances.Select(x => x.BuildVersion).ToHashSet(StringComparer.Ordinal);
        var all = registrations.OrderBy(x => x.RegisteredUtc).ToList();
        var used = all.Where(x => running.Contains(x.BuildVersion)).ToList();
        return Shared([.. (used.Count > 0 ? used : all).Select(x => capabilities.GetValueOrDefault((x.ServiceName, x.ServiceVersion, x.BuildVersion))).OfType<RegistryDocument>()], service, version);
    }

    private static RegistryDocument Shared(List<RegistryDocument> builds, string service, string version)
    {
        var oldest = builds.FirstOrDefault();
        var reference = new ServiceReference { Name = service, Version = version };
        var baseService = oldest?.Services.FirstOrDefault(x => Is(x.Id.Name, x.Id.Version, service, version));
        var publications = builds.ConvertAll(x => x.Services.FirstOrDefault(s => Is(s.Id.Name, s.Id.Version, service, version)));
        var processes = baseService?.Processes ?? [];
        var queryables = baseService?.Queryables ?? [];
        if (builds.Count > 1)
        {
            processes = [.. processes.Where(p => publications.TrueForAll(s => s?.Processes.Any(o => SameName(o.Id, p.Id)) == true))];
            queryables = [.. queryables.Where(q => publications.TrueForAll(s => s?.Queryables.Any(o => SameName(o.Id, q.Id)) == true))
                .Select(q => q with { Views = [.. q.Views.Where(v => publications.TrueForAll(s => s?.Queryables.First(o => SameName(o.Id, q.Id)).Views.Any(o => SameName(o.Id, v.Id)) == true))] })];
        }

        processes = [.. processes.Select(p => IntersectProcess(p, publications))];
        queryables = [.. queryables.Select(q => IntersectQueryable(q, publications))];
        return new RegistryDocument
        {
            Contract = Contract(),
            Snapshot = new RegistrySnapshot { GeneratedAt = oldest?.Snapshot.GeneratedAt ?? default },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition
            {
                Id = reference,
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Processes = processes,
                Queryables = queryables,
            }],
        };
    }

    private static ProcessDefinition IntersectProcess(ProcessDefinition process, List<ServiceDefinition?> publications)
    {
        var steps = process.Steps.Where(step => publications.TrueForAll(s => s?.Processes.First(p => SameName(p.Id, process.Id)).Steps.Any(other => SameName(other.Id, step.Id)) == true)).ToArray();
        var ids = steps.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var related = publications.Select(s => s?.Processes.FirstOrDefault(other => SameName(other.Id, process.Id))).ToArray();
        return process with
        {
            Bindings = IntersectBindings(process.Bindings, related.Select(other => other?.Bindings)),
            InitialSteps = [.. process.InitialSteps.Where(ids.Contains)],
            Steps = [.. steps.Select(step => step with
            {
                Bindings = IntersectBindings(step.Bindings, related.Select(other => other?.Steps.FirstOrDefault(candidate => SameName(candidate.Id, step.Id))?.Bindings)),
                Availability = step.Availability with
                {
                    DependsOn = [.. step.Availability.DependsOn.Where(ids.Contains)],
                    AvailableAfter = [.. step.Availability.AvailableAfter.Where(ids.Contains)],
                    AvailableUntil = [.. step.Availability.AvailableUntil.Where(ids.Contains)],
                },
            })],
        };
    }

    private static QueryableDefinition IntersectQueryable(QueryableDefinition queryable, List<ServiceDefinition?> publications)
    {
        var related = publications.Select(s => s?.Queryables.FirstOrDefault(other => SameName(other.Id, queryable.Id))).ToArray();
        return queryable with
        {
            Bindings = IntersectBindings(queryable.Bindings, related.Select(other => other?.Bindings)),
            Views = [.. queryable.Views.Select(view => view with
            {
                Bindings = IntersectBindings(view.Bindings, related.Select(other => other?.Views.FirstOrDefault(candidate => SameName(candidate.Id, view.Id))?.Bindings)),
            })],
        };
    }

    private static IReadOnlyList<BindingDefinition> IntersectBindings(IReadOnlyList<BindingDefinition> selected,
        IEnumerable<IReadOnlyList<BindingDefinition>?> others) =>
        [.. selected.Where(binding => others.All(other => other?.Contains(binding) == true))];

    private List<MissingServiceDefinition> Missing(List<(string ServiceName, string ServiceVersion)> versions, List<ServiceDefinition> services)
    {
        var expected = options.Expected
            .SelectMany(x => x.Versions.Select(v => (x.ServiceName, Version: v)))
            .Where(x => !versions.Exists(v => Is(v.ServiceName, v.ServiceVersion, x.ServiceName, x.Version)))
            .Select(x => new MissingServiceDefinition { Service = new MissingServiceReference { Name = x.ServiceName, Version = x.Version }, Reason = "expected" });
        var lookups = services.SelectMany(s => s.Processes).SelectMany(p => p.Steps).SelectMany(s => s.Inputs)
            .Select(f => f.ValueSource?.Lookup.Service).OfType<ServiceReference>()
            .Where(lookup => !versions.Exists(v => Is(v.ServiceName, v.ServiceVersion, lookup.Name, lookup.Version)))
            .DistinctBy(lookup => $"{lookup.Name.ToLowerInvariant()}/{lookup.Version}", StringComparer.Ordinal)
            .Select(lookup => new MissingServiceDefinition { Service = new MissingServiceReference { Name = lookup.Name, Version = lookup.Version }, Reason = "lookup" });
        return [.. expected.Concat(lookups)];
    }

    private string[] CapabilityKey(RegistryStoreContents contents, DateTimeOffset now)
    {
        var builds = contents.Registrations.Select(x => $"{x.ServiceName}@{x.ServiceVersion}@{x.BuildVersion}").Order(StringComparer.Ordinal);
        var selected = contents.Instances.GroupBy(x => (x.ServiceName, x.ServiceVersion)).SelectMany(group =>
        {
            var live = group.Where(x => !string.Equals(StateOf(x, now, contents.WatchResumedUtc), RegistryInstanceStateNames.NotReady, StringComparison.Ordinal)).ToArray();
            IEnumerable<RegistryInstanceRecord> chosen = live.Length > 0 ? live : group;
            return chosen.Select(x => $"{x.ServiceName}@{x.ServiceVersion}@{x.BuildVersion}");
        }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return [.. builds, "selected", .. selected];
    }

    private static string[] StatusKey(IEnumerable<RegistryServiceStatus> statuses, bool includeInstances)
    {
        var key = new List<string>();
        foreach (var service in statuses)
        {
            key.Add(service.Service.Name);
            key.Add(service.Service.Version);
            key.Add(service.IsCurrent ? "current" : "previous");
            key.Add(service.Availability.Status);

            if (includeInstances)
            {
                key.Add(service.Instances.Count.ToString(CultureInfo.InvariantCulture));
                foreach (var instance in service.Instances)
                {
                    key.Add(instance.InstanceId.ToString("N"));
                    key.Add(instance.State);
                }
            }
        }

        return [.. key];
    }

    private static string Version(ref string[] previous, ref string version, string[] current)
    {
        if (!previous.SequenceEqual(current, StringComparer.Ordinal))
        {
            previous = current;
            version = Guid.NewGuid().ToString("N");
        }

        return version;
    }

    private static bool Is(string service, string version, string otherService, string otherVersion) =>
        SameName(service, otherService) && string.Equals(version, otherVersion, StringComparison.Ordinal);

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

internal sealed record RegistryView(RegistryDocument Capabilities, RegistryDocument Contents, RegistryStatusDocument Status, RegistryAvailabilityDocument Availability);

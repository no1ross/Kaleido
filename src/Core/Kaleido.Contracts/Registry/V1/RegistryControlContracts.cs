namespace Kaleido.Contracts.Registry.V1;

/// <summary>One running service instance's proposed capability publication to a Registry authority.</summary>
/// <remarks>Registration identifies an instance, its logical service version and application build; it is not a request to register a physical destination.</remarks>
public sealed record RegistryRegistration
{
    /// <summary>The versioned Registry contract in which this publication is expressed.</summary>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>The exact service version that owns all the published processes and queryables.</summary>
    public required ServiceReference Service { get; init; }

    /// <summary>Opaque identity of the deployed service-application build publishing these capabilities.</summary>
    /// <remarks>Several instances of one service version may run the same build; a compatible replacement build may publish changed metadata without changing service-version identity. This label is not the Registry contract or NuGet package version.</remarks>
    public required string BuildVersion { get; init; }

    /// <summary>UUID identifying this running service instance for its lease and later heartbeats.</summary>
    /// <remarks>It does not reveal where the instance runs or serve as a URL or authorization token.</remarks>
    public required Guid InstanceId { get; init; }

    /// <summary>Process definitions the instance publishes for <see cref="Service"/>.</summary>
    public IReadOnlyList<ProcessDefinition> Processes { get; init; } = [];

    /// <summary>Queryable definitions the instance publishes for <see cref="Service"/>.</summary>
    public IReadOnlyList<QueryableDefinition> Queryables { get; init; } = [];

    /// <summary>Logical routes supplied by installed transports for this service version.</summary>
    /// <remarks>They contain no network origin; each route must identify the same service version as <see cref="Service"/>.</remarks>
    public IReadOnlyList<RouteDefinition> Routing { get; init; } = [];
}

/// <summary>A registered instance's report of its own local health to renew its lease.</summary>
public sealed record RegistryHeartbeat
{
    /// <summary>The Registry contract version of this report.</summary>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>Whether the reporting instance's local health checks pass.</summary>
    /// <remarks>False tells the authority this instance is not ready; it says nothing about another instance or downstream service.</remarks>
    public required bool Healthy { get; init; }
}

/// <summary>The authority's lease granted or renewed for one registered instance.</summary>
public sealed record RegistryLease
{
    /// <summary>The Registry contract version of this lease.</summary>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>The instance UUID to which this lease belongs.</summary>
    public required Guid InstanceId { get; init; }

    /// <summary>How frequently the authority expects this instance to heartbeat, in positive whole milliseconds.</summary>
    /// <remarks>The authority chooses the interval; the publisher does not decide its own renewal schedule.</remarks>
    public required long HeartbeatIntervalMilliseconds { get; init; }

    /// <summary>The UTC instant at which the instance stops counting as leased without renewal.</summary>
    public required DateTimeOffset LeaseUntilUtc { get; init; }
}

/// <summary>Detailed operational state of every service version known by an authority.</summary>
/// <remarks>This document includes instance observations for operations; ordinary capability discovery uses the service's overall availability instead.</remarks>
public sealed record RegistryStatusDocument
{
    /// <summary>The Registry contract version describing this status document.</summary>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>When the status was calculated and its opaque change token.</summary>
    /// <remarks>An unchanged status can retain its revision even as heartbeat timestamps advance.</remarks>
    public required RegistrySnapshot Snapshot { get; init; }

    /// <summary>Status details for each known logical service version.</summary>
    public IReadOnlyList<RegistryServiceStatus> Services { get; init; } = [];
}

/// <summary>Aggregate readiness, logical routes and individual instance states of one service version.</summary>
public sealed record RegistryServiceStatus
{
    /// <summary>The exact service version these observations describe.</summary>
    public required ServiceReference Service { get; init; }

    /// <summary>Whether the authority currently selects this version for an unpinned service reference.</summary>
    /// <remarks>It does not permit an explicit version-pinned lookup to drift to another version, and direct target selection remains separately configured.</remarks>
    public bool IsCurrent { get; init; }

    /// <summary>The service version's overall readiness, derived from its known instances and published routes.</summary>
    public required AvailabilityDefinition Availability { get; init; }

    /// <summary>Logical routes exposed by the service version; never a list of instance addresses.</summary>
    public IReadOnlyList<RouteDefinition> Routing { get; init; } = [];

    /// <summary>Count of known instances that have a current lease and report healthy.</summary>
    public int ReadyInstances { get; init; }

    /// <summary>Count of instances whose state cannot yet be determined since watching resumed.</summary>
    public int UnknownInstances { get; init; }

    /// <summary>Individual states of instances still known to the authority, ready or otherwise.</summary>
    public IReadOnlyList<RegistryInstanceStatus> Instances { get; init; } = [];
}

/// <summary>What an authority last observed about one running service instance.</summary>
public sealed record RegistryInstanceStatus
{
    /// <summary>The stable UUID of the registered instance being observed.</summary>
    public required Guid InstanceId { get; init; }

    /// <summary><c>ready</c>, <c>notReady</c> or <c>unknown</c>.</summary>
    /// <remarks>Ready requires a current lease and healthy report; notReady means unhealthy or expired; unknown means the authority has not yet heard from this instance after resuming observation.</remarks>
    public required string State { get; init; }

    /// <summary>UTC time of its last heartbeat, or its registration when no heartbeat has arrived.</summary>
    public required DateTimeOffset LastHeartbeatUtc { get; init; }
}

/// <summary>Service-version availability used by a participant to refresh its known capabilities.</summary>
/// <remarks>Unlike the detailed status document, this view omits individual instance states.</remarks>
public sealed record RegistryAvailabilityDocument
{
    /// <summary>The Registry contract version describing this availability document.</summary>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>When this availability was calculated and its opaque change token.</summary>
    public required RegistrySnapshot Snapshot { get; init; }

    /// <summary>The authority-selected period until a participant checks availability again, in positive whole milliseconds.</summary>
    public required long AvailabilityIntervalMilliseconds { get; init; }

    /// <summary>Optional opaque revision of the separately read capability definitions.</summary>
    /// <remarks>A participant whose held capability revision matches this value need not fetch the unchanged definitions just to refresh availability.</remarks>
    public string? CapabilitiesRevision { get; init; }

    /// <summary>Currentness, overall status and routes for each known service version, without instances.</summary>
    public IReadOnlyList<RegistryServiceAvailability> Services { get; init; } = [];
}

/// <summary>The currentness, overall readiness and published routes of one service version.</summary>
public sealed record RegistryServiceAvailability
{
    /// <summary>The exact service version being reported.</summary>
    public required ServiceReference Service { get; init; }

    /// <summary>Whether the authority selects this version for an unpinned central reference.</summary>
    public bool IsCurrent { get; init; }

    /// <summary>Aggregate service-version readiness, not a per-capability permission or guarantee of success.</summary>
    public required AvailabilityDefinition Availability { get; init; }

    /// <summary>The version's logical transport routes, without backend locations.</summary>
    public IReadOnlyList<RouteDefinition> Routing { get; init; } = [];
}

/// <summary>Stable failures returned by a Registry control operation.</summary>
public sealed record RegistryErrorResponse
{
    /// <summary>The Registry contract version used to describe this failure.</summary>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>Machine-readable failures with optional human-readable explanations.</summary>
    /// <remarks>These are Registry failures, not business messages or the incomplete-view diagnostics of a successful read.</remarks>
    public IReadOnlyList<RegistryError> Errors { get; init; } = [];
}

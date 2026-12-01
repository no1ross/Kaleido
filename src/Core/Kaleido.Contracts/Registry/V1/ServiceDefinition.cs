namespace Kaleido.Contracts.Registry.V1;

/// <summary>The capabilities and observed availability of one logical service version.</summary>
public sealed record ServiceDefinition
{
    /// <summary>The published service and its exact, required version.</summary>
    /// <remarks>This identity applies to the contained processes and queryables; they do not each choose a different service version.</remarks>
    public required ServiceReference Id { get; init; }

    /// <summary>Overall availability of this service version, not a separate status for each capability.</summary>
    /// <remarks>Availability reports readiness, not what this caller is authorized to invoke.</remarks>
    public required AvailabilityDefinition Availability { get; init; }

    /// <summary>Process definitions published by this service version and visible in this view.</summary>
    public IReadOnlyList<ProcessDefinition> Processes { get; init; } = [];

    /// <summary>Queryable source definitions published by this service version and visible in this view.</summary>
    public IReadOnlyList<QueryableDefinition> Queryables { get; init; } = [];
}

/// <summary>A stable reference to one named service at one exact logical version.</summary>
public sealed record ServiceReference
{
    /// <summary>The service's canonical machine name, not its human-readable label or network location.</summary>
    /// <remarks>Published names use lowercase letters, digits, underscores and hyphens; names compare without regard to case.</remarks>
    public required string Name { get; init; }

    /// <summary>The required version of the service's capability/state identity.</summary>
    /// <remarks>It is an opaque label matched exactly, not the Registry protocol version or application build number. A missing value never implies the current version.</remarks>
    public required string Version { get; init; }
}

/// <summary>Observed overall readiness of a registered service version.</summary>
public sealed record AvailabilityDefinition
{
    /// <summary>Service status: <c>notReported</c>, <c>available</c>, <c>degraded</c>, <c>unknown</c> or <c>unavailable</c>.</summary>
    /// <remarks><c>notReported</c> means no central report; <c>available</c> means every known instance is ready; <c>degraded</c> means some are ready; <c>unknown</c> means none is ready but some have not reported since watching resumed; <c>unavailable</c> means none is ready.</remarks>
    public required string Status { get; init; }
}

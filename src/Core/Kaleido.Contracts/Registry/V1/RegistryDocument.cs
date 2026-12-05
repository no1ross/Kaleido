namespace Kaleido.Contracts.Registry.V1;

/// <summary>A versioned description of the service capabilities visible in one Registry view.</summary>
/// <remarks>It may contain one service's local catalog or an aggregate. It describes published capabilities, not a process instance's current steps or business outcome.</remarks>
public sealed record RegistryDocument
{
    /// <summary>Identifies which Registry contract gives this document its meaning.</summary>
    /// <remarks>Neither a service version, deployed application build nor snapshot revision determines this version.</remarks>
    public required RegistryContractDescriptor Contract { get; init; }

    /// <summary>When this view was generated, whether it is incomplete and its optional change token.</summary>
    public required RegistrySnapshot Snapshot { get; init; }

    /// <summary>Logical service versions and their published Process and Queryable definitions.</summary>
    /// <remarks>A local view contains only its publisher; an aggregate may contain several. A caller-filtered view includes only capabilities visible to that caller.</remarks>
    public IReadOnlyList<ServiceDefinition> Services { get; init; } = [];

    /// <summary>Logical routes to service versions, without network origins or instance addresses.</summary>
    /// <remarks>Each route groups the details supplied by installed transports; consumers must use a trusted destination chosen outside this document.</remarks>
    public IReadOnlyList<RouteDefinition> Routing { get; init; } = [];

    /// <summary>Read failures and expected-but-missing services affecting the completeness of this view.</summary>
    /// <remarks>Capabilities hidden from a caller by authorization are not themselves diagnostics or evidence of an incomplete Registry.</remarks>
    public required RegistryDiagnostics Diagnostics { get; init; }
}

/// <summary>Identifies the Registry protocol that defines the meaning of a document or control message.</summary>
public sealed record RegistryContractDescriptor
{
    /// <summary>The stable protocol name, <c>kaleido-registry</c> for these V1 definitions.</summary>
    public required string Name { get; init; }

    /// <summary>The contract version, <c>1.0</c>, independently of service, build and package versions.</summary>
    public required string Version { get; init; }
}

/// <summary>Generation time, completeness and change identity of one Registry view.</summary>
public sealed record RegistrySnapshot
{
    /// <summary>When the underlying view was generated, in UTC.</summary>
    /// <remarks>A cached view retains its original generation time; serving it again does not make its contents newer.</remarks>
    public required DateTimeOffset GeneratedAt { get; init; }

    /// <summary>Optional opaque token for changes to this view, not a service or contract version.</summary>
    /// <remarks>Consumers compare tokens for equality only. A caller-filtered view must not reuse the token of another caller's view.</remarks>
    public string? Revision { get; init; }

    /// <summary>Whether read errors or expected-but-missing services make this view incomplete.</summary>
    /// <remarks>Caller-based filtering alone does not make a view partial; the matching diagnostics describe why data is absent.</remarks>
    public bool Partial { get; init; }
}

/// <summary>Reasons a Registry view is incomplete, distinct from ordinary service unavailability.</summary>
public sealed record RegistryDiagnostics
{
    /// <summary>Parts of the Registry whose information could not be read.</summary>
    /// <remarks>These are failed reads; they do not mean a registered service has no ready instances.</remarks>
    public IReadOnlyList<RegistryError> Errors { get; init; } = [];

    /// <summary>Expected service versions for which no registration is known.</summary>
    /// <remarks>An absent service is distinct from a registered service whose availability is <c>unavailable</c>.</remarks>
    public IReadOnlyList<MissingServiceDefinition> MissingServices { get; init; } = [];
}

/// <summary>One failed Registry read with a stable reason and optional explanation.</summary>
public sealed record RegistryError
{
    /// <summary>A machine-readable failure code used without parsing <see cref="Message"/>.</summary>
    public required string Code { get; init; }

    /// <summary>The part of the Registry or known source whose read failed.</summary>
    public required string Source { get; init; }

    /// <summary>Optional explanation intended for a person, not a stable decision token.</summary>
    public string? Message { get; init; }
}

/// <summary>A service expected by configuration or a lookup but not registered.</summary>
public sealed record MissingServiceDefinition
{
    /// <summary>The expected service, with an exact version when one was required.</summary>
    /// <remarks>Configuration can expect any registered version; a lookup always expects its pinned version.</remarks>
    public required MissingServiceReference Service { get; init; }

    /// <summary>Why it is expected: <c>expected</c> from configuration or <c>lookup</c> from a step reference.</summary>
    public required string Reason { get; init; }

    /// <summary>Optional human-readable context for the missing service.</summary>
    public string? Message { get; init; }
}

/// <summary>Names a service whose registration is missing, optionally at a specific version.</summary>
public sealed record MissingServiceReference
{
    /// <summary>The stable, canonical service name that was expected.</summary>
    public required string Name { get; init; }

    /// <summary>The expected exact version, if pinned; absent when any registered version would suffice.</summary>
    /// <remarks>A missing-service lookup always pins a version. Ordinary service and lookup references use <see cref="ServiceReference"/> instead.</remarks>
    public string? Version { get; init; }
}

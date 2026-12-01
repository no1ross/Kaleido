namespace Kaleido.Contracts.Registry.V1;

/// <summary>Stable identifiers of the Registry V1 contract, not of a service deployment.</summary>
public static class RegistryContractNames
{
    /// <summary>The name <c>kaleido-registry</c> used by every V1 Registry document and control message.</summary>
    public const string Registry = "kaleido-registry";

    /// <summary>The V1 protocol version <c>1.0</c>, independent of package, service, build and snapshot versions.</summary>
    public const string Version = "1.0";
}

/// <summary>Recognized states of an entire logical service version.</summary>
public static class RegistryAvailabilityNames
{
    /// <summary>No central availability report is known, as in a local-only service catalog.</summary>
    public const string NotReported = "notReported";

    /// <summary>Every known instance is ready and a usable transport is published.</summary>
    public const string Available = "available";

    /// <summary>Some, but not all, known instances are ready.</summary>
    public const string Degraded = "degraded";

    /// <summary>No instance is ready, but some have not yet reported since the authority resumed watching.</summary>
    public const string Unknown = "unknown";

    /// <summary>No known instance is ready or no usable transport is published.</summary>
    public const string Unavailable = "unavailable";
}

/// <summary>The supported purposes of a published process step.</summary>
public static class StepPurposeNames
{
    /// <summary>A business-capability step whose input is defined with the step.</summary>
    public const string Operation = "operation";

    /// <summary>A step answering a separate pending information request from a running process.</summary>
    public const string Information = "information";
}

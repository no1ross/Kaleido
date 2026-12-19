using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Server;

// The control registry's writes (#553): an instance registers, heartbeats and deregisters. Each is checked
// against the services the caller may register - its app roles naming them, and the optional registrants
// map - unless the host's AuthorizationMode is None (the endpoints check RegistrantPolicy first).
// A heartbeat and a deregistration are one conditional write each: the store checks the instance's
// service against what the caller may register in the same statement.
internal interface IControlRegistry
{
    Task<RegistryAnswer> RegisterAsync(RegistryRegistration registration, RegistryCaller registrant, CancellationToken cancellationToken);

    Task<RegistryAnswer> HeartbeatAsync(Guid instanceId, RegistryHeartbeat heartbeat, RegistryCaller registrant, CancellationToken cancellationToken);

    Task<RegistryAnswer> DeregisterAsync(Guid instanceId, RegistryCaller registrant, CancellationToken cancellationToken);
}

internal sealed class ControlRegistry(
    IKaleidoRegistryStore store,
    IRegistryCache cache,
    KaleidoRegistryOptions options,
    IRegistryRegistrants registrants,
    KaleidoServerOptions serverOptions,
    IEnumerable<IRegistryTransportPublicationValidator> validators,
    TimeProvider time)
    : IControlRegistry
{
    private readonly IRegistryTransportPublicationValidator[] _validators = [.. validators];

    public async Task<RegistryAnswer> RegisterAsync(RegistryRegistration registration, RegistryCaller registrant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (!ValidContract(registration.Contract) || registration.Service is null)
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, "Unsupported Registry contract or missing service.");
        }

        // Check caller-controlled identity and collections before asking the installed validator.
        if (InvalidIdentity(registration) is { } invalidIdentity)
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, invalidIdentity);
        }

        if (Invalid(registration) is { } problem)
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, problem);
        }

        if (serverOptions.AuthorizationMode != KaleidoAuthorizationMode.None && !registrants.MayRegister(registrant, registration.Service.Name))
        {
            return NotAllowed();
        }

        var now = time.GetUtcNow();

        // One record per service version and build: the capabilities are stamped with the version and
        // stored once; every instance of that build adds only its own row.
        var capabilities = Publication(registration, now);
        await store.AddRegistrationAsync(
            new RegistryRegistrationRecord { ServiceName = registration.Service.Name, ServiceVersion = registration.Service.Version, BuildVersion = registration.BuildVersion, RegisteredUtc = now },
            capabilities,
            cancellationToken);
        await store.SaveInstanceAsync(
            new RegistryInstanceRecord { InstanceId = registration.InstanceId, ServiceName = registration.Service.Name, ServiceVersion = registration.Service.Version, BuildVersion = registration.BuildVersion, RegisteredUtc = now, LastHeartbeatUtc = now },
            cancellationToken);

        // The first version registered becomes the service's current one; a later one never takes over here.
        await store.GetOrSetCurrentVersionAsync(registration.Service.Name, registration.Service.Version, cancellationToken);
        await cache.InvalidateViewAsync(cancellationToken);

        return RegistryAnswer.Leased(Lease(registration.InstanceId, now));
    }

    private static RegistryDocument Publication(RegistryRegistration registration, DateTimeOffset now) =>
        new()
        {
            Contract = registration.Contract,
            Snapshot = new RegistrySnapshot { GeneratedAt = now },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition
            {
                Id = registration.Service,
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Processes = registration.Processes,
                Queryables = registration.Queryables,
            }],
        };

    public async Task<RegistryAnswer> HeartbeatAsync(Guid instanceId, RegistryHeartbeat heartbeat, RegistryCaller registrant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        if (!ValidContract(heartbeat.Contract))
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, "Unsupported Registry contract.");
        }

        var now = time.GetUtcNow();
        var change = await store.RenewInstanceAsync(instanceId, now, heartbeat.Healthy, AllowedServices(registrant), cancellationToken);

        return change == RegistryInstanceChange.Done ? RegistryAnswer.Leased(Lease(instanceId, now)) : Refused(change, instanceId);
    }

    public async Task<RegistryAnswer> DeregisterAsync(Guid instanceId, RegistryCaller registrant, CancellationToken cancellationToken)
    {
        var change = await store.RemoveInstanceAsync(instanceId, AllowedServices(registrant), cancellationToken);
        if (change != RegistryInstanceChange.Done)
        {
            return Refused(change, instanceId);
        }

        await cache.InvalidateViewAsync(cancellationToken);
        return RegistryAnswer.Removed;
    }

    // Null (any service) when authorization is not enforced (development only).
    private IReadOnlyCollection<string>? AllowedServices(RegistryCaller registrant) =>
        serverOptions.AuthorizationMode != KaleidoAuthorizationMode.None ? registrants.ServicesOf(registrant) ?? [] : null;

    private RegistryLease Lease(Guid instanceId, DateTimeOffset now) =>
        new() { Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version }, InstanceId = instanceId, HeartbeatIntervalMilliseconds = (long)options.HeartbeatInterval.TotalMilliseconds, LeaseUntilUtc = now + options.Lease };

    private static bool ValidContract(RegistryContractDescriptor? contract) =>
        contract is { Name: RegistryContractNames.Registry, Version: RegistryContractNames.Version };

    private string? Invalid(RegistryRegistration registration)
    {
        var lookups = registration.Processes.SelectMany(process => process.Steps ?? [])
            .Where(step => step is not null)
            .SelectMany(step => step.Inputs ?? [])
            .Where(input => input is not null)
            .Select(input => input.ValueSource)
            .OfType<ValueSourceDefinition>();
        if (lookups.Any(source => !string.Equals(source.Kind, "lookup", StringComparison.Ordinal) || source.Lookup?.Service is null
            || !KaleidoServiceOptions.IsValidServiceName(source.Lookup.Service.Name)
            || !KaleidoServiceOptions.IsValidServiceVersion(source.Lookup.Service.Version)))
        {
            return "Each published lookup must name a valid target service and version.";
        }

        if (_validators.Length != 1)
        {
            return "A registration requires exactly one installed HTTP publication validator.";
        }

        return _validators[0].Validate(registration);
    }

    private static string? InvalidIdentity(RegistryRegistration registration)
    {
        if (!KaleidoServiceOptions.IsValidServiceName(registration.Service.Name))
        {
            return $"'{registration.Service.Name}' is not a service name.";
        }

        if (!KaleidoServiceOptions.IsValidServiceVersion(registration.Service.Version))
        {
            return "Every registration names its service version: 1 to 64 ASCII letters, digits, '.', '-' or '_', starting with a letter or digit.";
        }

        if (!KaleidoServiceOptions.IsValidServiceVersion(registration.BuildVersion))
        {
            return "Every registration names the deployed application's build version: 1 to 64 ASCII letters, digits, '.', '-' or '_'.";
        }

        if (registration.InstanceId == Guid.Empty)
        {
            return "The instance id is empty.";
        }

        if (registration.Processes is null || registration.Queryables is null
            || registration.Processes.Any(x => x is null) || registration.Queryables.Any(x => x is null))
        {
            return "A registration's capabilities must be collections without null entries.";
        }

        return null;
    }

    private static RegistryAnswer Refused(RegistryInstanceChange change, Guid instanceId) =>
        change == RegistryInstanceChange.NotAllowed
            ? NotAllowed()
            : RegistryAnswer.Failed(RegistryAnswerKind.Unknown, RegistryErrorCodes.InstanceUnknown, $"Instance {instanceId} is not registered; register it again.");

    private static RegistryAnswer NotAllowed() =>
        RegistryAnswer.Failed(RegistryAnswerKind.NotAllowed, RegistryErrorCodes.RegistrantNotAllowed, "The caller may not register this service: it has no app role naming it (Kaleido:Registry:Authority:RegistrantRolePrefix) and the Kaleido:Registry:Authority:Registrants map does not list it.");
}

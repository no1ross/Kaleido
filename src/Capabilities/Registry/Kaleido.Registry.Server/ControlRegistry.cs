namespace Kaleido.Registry.Server;

// The control registry's writes (#553): an instance registers, heartbeats and deregisters. Each is checked
// against the services the caller may register - its app roles naming them, and the optional registrants
// map - unless the host's AuthorizationMode is None (the endpoints check RegistrantPolicy first).
// A heartbeat and a deregistration are one conditional write each: the store checks the instance's
// service against what the caller may register in the same statement.
internal interface IControlRegistry
{
    Task<RegistryAnswer> RegisterAsync(RegistryInstanceRegistration registration, RegistryCaller registrant, CancellationToken cancellationToken);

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

    public async Task<RegistryAnswer> RegisterAsync(RegistryInstanceRegistration registration, RegistryCaller registrant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        var transports = registration.Transports is { Count: > 0 } declared
            ? declared
            : [.. _validators.Select(validator => validator.DefaultRoute(registration)).OfType<RegistryTransportRoute>()];

        if (Invalid(registration, transports) is { } problem)
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, problem);
        }

        if (serverOptions.AuthorizationMode != KaleidoAuthorizationMode.None && !registrants.MayRegister(registrant, registration.ServiceName))
        {
            return NotAllowed();
        }

        var now = time.GetUtcNow();

        // One record per service version and build: the capabilities are stamped with the version and
        // stored once; every instance of that build adds only its own row.
        var publishedTransports = transports.Select(x => x with { Transport = x.Transport.ToLowerInvariant() }).ToArray();
        var capabilities = new KaleidoRegistry
        {
            Processes = [.. registration.Processes.Select(x => x with { ServiceVersion = registration.ServiceVersion })],
            Queryables = [.. registration.Queryables.Select(x => x with { ServiceVersion = registration.ServiceVersion })],
            Routes = [new RegistryServiceRoute { ServiceName = registration.ServiceName, ServiceVersion = registration.ServiceVersion, Transports = publishedTransports }],
        };
        await store.AddRegistrationAsync(
            new RegistryRegistrationRecord { ServiceName = registration.ServiceName, ServiceVersion = registration.ServiceVersion, BuildVersion = registration.BuildVersion, RegisteredUtc = now },
            capabilities,
            cancellationToken);
        await store.SaveInstanceAsync(
            new RegistryInstanceRecord { InstanceId = registration.InstanceId, ServiceName = registration.ServiceName, ServiceVersion = registration.ServiceVersion, BuildVersion = registration.BuildVersion, RegisteredUtc = now, LastHeartbeatUtc = now },
            cancellationToken);

        // The first version registered becomes the service's current one; a later one never takes over here.
        await store.GetOrSetCurrentVersionAsync(registration.ServiceName, registration.ServiceVersion, cancellationToken);
        await cache.InvalidateViewAsync(cancellationToken);

        return RegistryAnswer.Leased(Lease(registration.InstanceId, now));
    }

    public async Task<RegistryAnswer> HeartbeatAsync(Guid instanceId, RegistryHeartbeat heartbeat, RegistryCaller registrant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);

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
        serverOptions.AuthorizationMode != KaleidoAuthorizationMode.None ? registrants.ServicesOf(registrant) : null;

    private RegistryLease Lease(Guid instanceId, DateTimeOffset now) =>
        new() { InstanceId = instanceId, HeartbeatInterval = options.HeartbeatInterval, LeaseUntilUtc = now + options.Lease };

    private string? Invalid(RegistryInstanceRegistration registration, IReadOnlyCollection<RegistryTransportRoute> transports)
    {
        if (!KaleidoServiceOptions.IsValidServiceName(registration.ServiceName))
        {
            return $"'{registration.ServiceName}' is not a service name.";
        }

        if (!KaleidoServiceOptions.IsValidServiceVersion(registration.ServiceVersion))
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

        if (registration.Processes.Select(x => x.ServiceName).Concat(registration.Queryables.Select(x => x.ServiceName))
            .Any(x => !string.Equals(x, registration.ServiceName, StringComparison.OrdinalIgnoreCase)))
        {
            return $"A registration of '{registration.ServiceName}' carries capabilities of another service.";
        }

        var lookups = registration.Processes.SelectMany(process => process.Steps ?? [])
            .Where(step => step is not null)
            .SelectMany(step => step.Fields ?? [])
            .Where(field => field is not null)
            .Select(field => field.Lookup)
            .OfType<ProcessFieldLookup>();
        if (lookups.Any(lookup => !KaleidoServiceOptions.IsValidServiceName(lookup.ServiceName)
            || !KaleidoServiceOptions.IsValidServiceVersion(lookup.ServiceVersion)))
        {
            return "Each published lookup must name a valid target service and version.";
        }

        return InvalidTransports(registration, transports);
    }

    private string? InvalidTransports(RegistryInstanceRegistration registration, IReadOnlyCollection<RegistryTransportRoute> transports)
    {
        if (registration.Transports is null)
        {
            return "A registration's transports must be a collection.";
        }

        if (transports.Count == 0 && (registration.Processes.Count > 0 || registration.Queryables.Count > 0))
        {
            return "A capability registration must declare a supported transport.";
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var transport in transports)
        {
            if (transport is null || string.IsNullOrWhiteSpace(transport.Transport) || !seen.Add(transport.Transport))
            {
                return "Each transport must have a unique nonempty name.";
            }

            var matching = _validators.Where(validator => string.Equals(validator.Transport, transport.Transport, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matching.Length != 1)
            {
                return $"The registry has no unique installed validator for transport '{transport.Transport}'.";
            }

            if (matching[0].Validate(registration, transport) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static RegistryAnswer Refused(RegistryInstanceChange change, Guid instanceId) =>
        change == RegistryInstanceChange.NotAllowed
            ? NotAllowed()
            : RegistryAnswer.Failed(RegistryAnswerKind.Unknown, RegistryErrorCodes.InstanceUnknown, $"Instance {instanceId} is not registered; register it again.");

    private static RegistryAnswer NotAllowed() =>
        RegistryAnswer.Failed(RegistryAnswerKind.NotAllowed, RegistryErrorCodes.RegistrantNotAllowed, "The caller may not register this service: it has no app role naming it (Kaleido:Registry:RegistrantRolePrefix) and the Kaleido:Registry:Registrants map does not list it.");
}

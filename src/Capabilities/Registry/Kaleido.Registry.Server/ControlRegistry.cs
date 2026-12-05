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

        // Check caller-controlled identity and collections before asking an installed validator for a default.
        if (InvalidIdentity(registration) is { } invalidIdentity)
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, invalidIdentity);
        }

        if (registration.Routing is null)
        {
            return RegistryAnswer.Failed(RegistryAnswerKind.Invalid, RegistryErrorCodes.InvalidRegistration, "A registration's routing must be a collection.");
        }

        var routes = registration.Routing is { Count: > 0 } declared
            ? declared
            : [new RouteDefinition
            {
                Service = registration.Service,
                Transports = [.. _validators.Select(validator => validator.DefaultRoute(registration)).OfType<TransportRouteDefinition>()],
            }];
        if (Invalid(registration, routes) is { } problem)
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
        var capabilities = Publication(registration, routes, now);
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

    private static RegistryDocument Publication(RegistryRegistration registration, IReadOnlyList<RouteDefinition> routes, DateTimeOffset now) =>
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
            Routing = [.. routes.Select(route => route with
            {
                Transports = [.. route.Transports.Select(transport => transport with { Transport = transport.Transport.ToLowerInvariant() })],
            })],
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

    private string? Invalid(RegistryRegistration registration, IReadOnlyList<RouteDefinition> routes)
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

        return InvalidTransports(registration, routes);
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

    private string? InvalidTransports(RegistryRegistration registration, IReadOnlyList<RouteDefinition> routes)
    {
        if (registration.Routing?.Any(route => route is null) != false || routes.Count != 1)
        {
            return "A registration must publish one route for its service version.";
        }

        var route = routes[0];
        if (route.Service is null || !string.Equals(route.Service.Name, registration.Service.Name, StringComparison.Ordinal)
            || !string.Equals(route.Service.Version, registration.Service.Version, StringComparison.Ordinal)
            || route.Transports is null)
        {
            return "A route must identify the exact registered service version and have transports.";
        }

        if (route.Transports.Count == 0 && (registration.Processes.Count > 0 || registration.Queryables.Count > 0))
        {
            return "A capability registration must declare a supported transport.";
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var transport in route.Transports)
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

        var bindings = registration.Processes.SelectMany(process => (process.Bindings ?? [])
                .Concat((process.Steps ?? []).Where(step => step is not null).SelectMany(step => step.Bindings ?? [])))
            .Concat(registration.Queryables.SelectMany(queryable => (queryable.Bindings ?? [])
                .Concat((queryable.Views ?? []).Where(view => view is not null).SelectMany(view => view.Bindings ?? []))));
        return bindings.Any(binding => binding is null || !seen.Contains(binding.Transport))
            ? "Every capability binding must name a declared and validated transport route."
            : null;
    }

    private static RegistryAnswer Refused(RegistryInstanceChange change, Guid instanceId) =>
        change == RegistryInstanceChange.NotAllowed
            ? NotAllowed()
            : RegistryAnswer.Failed(RegistryAnswerKind.Unknown, RegistryErrorCodes.InstanceUnknown, $"Instance {instanceId} is not registered; register it again.");

    private static RegistryAnswer NotAllowed() =>
        RegistryAnswer.Failed(RegistryAnswerKind.NotAllowed, RegistryErrorCodes.RegistrantNotAllowed, "The caller may not register this service: it has no app role naming it (Kaleido:Registry:RegistrantRolePrefix) and the Kaleido:Registry:Registrants map does not list it.");
}

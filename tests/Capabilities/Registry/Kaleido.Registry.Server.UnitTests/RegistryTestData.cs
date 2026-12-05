using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Server.UnitTests;

// Registrations, instances and capabilities for the registry's tests.
internal static class RegistryTestData
{
    public static readonly DateTimeOffset Start = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    public static ProcessDefinition ProcessorWith(string service, params string[] steps) =>
        new()
        {
            Id = service,
            InitialSteps = steps,
            Steps = [.. steps.Select(x => new StepDefinition
            {
                Id = x,
                Availability = new StepAvailabilityDefinition(),
                Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
            })],
        };

    public static QueryableDefinition SourceWith(string service, string name, params string[] views) =>
        new()
        {
            Id = name,
            Views = [.. views.Select(x => new QueryableViewDefinition
            {
                Id = x,
                Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "object" } },
            })],
        };

    // One build's registry entry: its processes and query sources.
    public static RegistryDocument Entry(IReadOnlyList<ProcessDefinition> processes, IReadOnlyList<QueryableDefinition> queryables, string service = "radiology", string version = "2026-11") =>
        new()
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = Start },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition
            {
                Id = new ServiceReference { Name = service, Version = version },
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Processes = processes,
                Queryables = queryables,
            }],
        };

    // A registration and its model, as the store keeps them.
    public static (RegistryRegistrationRecord Record, RegistryDocument Capabilities) Registration(string service, string version, RegistryDocument entry, DateTimeOffset? registered = null, string buildVersion = "1.0.0-preview.1") =>
        (new RegistryRegistrationRecord
        {
            ServiceName = service,
            ServiceVersion = version,
            BuildVersion = buildVersion,
            RegisteredUtc = registered ?? Start,
        }, entry);

    public static RegistryInstanceRecord Instance(RegistryRegistrationRecord registration, DateTimeOffset lastHeartbeat, bool healthy = true) =>
        new()
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = registration.ServiceName,
            ServiceVersion = registration.ServiceVersion,
            BuildVersion = registration.BuildVersion,
            Healthy = healthy,
            RegisteredUtc = registration.RegisteredUtc,
            LastHeartbeatUtc = lastHeartbeat,
        };
}

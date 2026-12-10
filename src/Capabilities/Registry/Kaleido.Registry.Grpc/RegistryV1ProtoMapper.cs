using System.Globalization;
using Kaleido.Exceptions;
using C = Kaleido.Contracts.Registry.V1;
using W = Kaleido.Registry.Grpc.V1;

namespace Kaleido.Registry.Grpc;

internal interface IRegistryV1ProtoMapper
{
    W.RegistryDocumentV1 ToWire(C.RegistryDocument source);

    C.RegistryDocument FromWire(W.RegistryDocumentV1 source);

    W.RegistryRegistrationV1 ToWire(C.RegistryRegistration source);

    C.RegistryRegistration FromWire(W.RegistryRegistrationV1 source);

    W.RegistryHeartbeatRequestV1 ToWire(C.RegistryHeartbeat source, Guid instanceId);

    (Guid InstanceId, C.RegistryHeartbeat Heartbeat) FromWire(W.RegistryHeartbeatRequestV1 source);

    W.RegistryDeregisterRequestV1 ToWire(C.RegistryContractDescriptor contract, Guid instanceId);

    (C.RegistryContractDescriptor Contract, Guid InstanceId) FromWire(W.RegistryDeregisterRequestV1 source);

    W.RegistryLeaseV1 ToWire(C.RegistryLease source);

    C.RegistryLease FromWire(W.RegistryLeaseV1 source);

    W.RegistryAvailabilityV1 ToWire(C.RegistryAvailabilityDocument source);

    C.RegistryAvailabilityDocument FromWire(W.RegistryAvailabilityV1 source);

    W.RegistryStatusV1 ToWire(C.RegistryStatusDocument source);

    C.RegistryStatusDocument FromWire(W.RegistryStatusV1 source);

    W.RegistryErrorResponseV1 ToWire(C.RegistryErrorResponse source);

    C.RegistryErrorResponse FromWire(W.RegistryErrorResponseV1 source);
}

internal sealed class RegistryV1ProtoMapper : IRegistryV1ProtoMapper
{
    public W.RegistryDocumentV1 ToWire(C.RegistryDocument source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.RegistryDocumentV1
        {
            Contract = ToWire(source.Contract),
            Snapshot = ToWire(source.Snapshot),
            Diagnostics = ToWire(source.Diagnostics),
        };
        result.Services.Add(source.Services.Select(ToWire));
        result.Routing.Add(source.Routing.Select(ToWire));
        return result;
    }

    public C.RegistryDocument FromWire(W.RegistryDocumentV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new C.RegistryDocument
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            Snapshot = FromWire(Required(source.Snapshot, nameof(source.Snapshot))),
            Services = [.. source.Services.Select(FromWire)],
            Routing = [.. source.Routing.Select(FromWire)],
            Diagnostics = FromWire(Required(source.Diagnostics, nameof(source.Diagnostics))),
        };
    }

    public W.RegistryRegistrationV1 ToWire(C.RegistryRegistration source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.RegistryRegistrationV1
        {
            Contract = ToWire(source.Contract),
            Service = ToWire(source.Service),
            BuildVersion = source.BuildVersion,
            InstanceId = source.InstanceId.ToString("D"),
        };
        result.Processes.Add(source.Processes.Select(ToWire));
        result.Queryables.Add(source.Queryables.Select(ToWire));
        result.Routing.Add(source.Routing.Select(ToWire));
        return result;
    }

    public C.RegistryRegistration FromWire(W.RegistryRegistrationV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new C.RegistryRegistration
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            Service = FromWire(Required(source.Service, nameof(source.Service))),
            BuildVersion = source.BuildVersion,
            InstanceId = Guid.Parse(source.InstanceId),
            Processes = [.. source.Processes.Select(FromWire)],
            Queryables = [.. source.Queryables.Select(FromWire)],
            Routing = [.. source.Routing.Select(FromWire)],
        };
    }

    public W.RegistryHeartbeatRequestV1 ToWire(C.RegistryHeartbeat source, Guid instanceId)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new W.RegistryHeartbeatRequestV1
        {
            Contract = ToWire(source.Contract),
            InstanceId = instanceId.ToString("D"),
            Healthy = source.Healthy,
        };
    }

    public (Guid InstanceId, C.RegistryHeartbeat Heartbeat) FromWire(W.RegistryHeartbeatRequestV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return (Guid.Parse(source.InstanceId), new C.RegistryHeartbeat
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            Healthy = source.Healthy,
        });
    }

    public W.RegistryDeregisterRequestV1 ToWire(C.RegistryContractDescriptor contract, Guid instanceId)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return new W.RegistryDeregisterRequestV1
        {
            Contract = ToWire(contract),
            InstanceId = instanceId.ToString("D"),
        };
    }

    public (C.RegistryContractDescriptor Contract, Guid InstanceId) FromWire(W.RegistryDeregisterRequestV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return (FromWire(Required(source.Contract, nameof(source.Contract))), Guid.Parse(source.InstanceId));
    }

    public W.RegistryLeaseV1 ToWire(C.RegistryLease source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new W.RegistryLeaseV1
        {
            Contract = ToWire(source.Contract),
            InstanceId = source.InstanceId.ToString("D"),
            HeartbeatIntervalMilliseconds = source.HeartbeatIntervalMilliseconds,
            LeaseUntilUtc = source.LeaseUntilUtc.ToString("O", CultureInfo.InvariantCulture),
        };
    }

    public C.RegistryLease FromWire(W.RegistryLeaseV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new C.RegistryLease
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            InstanceId = Guid.Parse(source.InstanceId),
            HeartbeatIntervalMilliseconds = source.HeartbeatIntervalMilliseconds,
            LeaseUntilUtc = DateTimeOffset.Parse(source.LeaseUntilUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        };
    }

    public W.RegistryAvailabilityV1 ToWire(C.RegistryAvailabilityDocument source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.RegistryAvailabilityV1
        {
            Contract = ToWire(source.Contract),
            Snapshot = ToWire(source.Snapshot),
            AvailabilityIntervalMilliseconds = source.AvailabilityIntervalMilliseconds,
        };
        if (source.CapabilitiesRevision is { } revision)
        {
            result.CapabilitiesRevision = revision;
        }

        result.Services.Add(source.Services.Select(ToWire));
        return result;
    }

    public C.RegistryAvailabilityDocument FromWire(W.RegistryAvailabilityV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new C.RegistryAvailabilityDocument
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            Snapshot = FromWire(Required(source.Snapshot, nameof(source.Snapshot))),
            AvailabilityIntervalMilliseconds = source.AvailabilityIntervalMilliseconds,
            CapabilitiesRevision = source.HasCapabilitiesRevision ? source.CapabilitiesRevision : null,
            Services = [.. source.Services.Select(FromWire)],
        };
    }

    public W.RegistryStatusV1 ToWire(C.RegistryStatusDocument source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.RegistryStatusV1 { Contract = ToWire(source.Contract), Snapshot = ToWire(source.Snapshot) };
        result.Services.Add(source.Services.Select(ToWire));
        return result;
    }

    public C.RegistryStatusDocument FromWire(W.RegistryStatusV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new C.RegistryStatusDocument
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            Snapshot = FromWire(Required(source.Snapshot, nameof(source.Snapshot))),
            Services = [.. source.Services.Select(FromWire)],
        };
    }

    public W.RegistryErrorResponseV1 ToWire(C.RegistryErrorResponse source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.RegistryErrorResponseV1 { Contract = ToWire(source.Contract) };
        result.Errors.Add(source.Errors.Select(ToWire));
        return result;
    }

    public C.RegistryErrorResponse FromWire(W.RegistryErrorResponseV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new C.RegistryErrorResponse
        {
            Contract = FromWire(Required(source.Contract, nameof(source.Contract))),
            Errors = [.. source.Errors.Select(FromWire)],
        };
    }

    private static W.RegistryContractV1 ToWire(C.RegistryContractDescriptor source) => new() { Name = source.Name, Version = source.Version };

    private static C.RegistryContractDescriptor FromWire(W.RegistryContractV1 source) => new() { Name = source.Name, Version = source.Version };

    private static W.RegistrySnapshotV1 ToWire(C.RegistrySnapshot source)
    {
        var result = new W.RegistrySnapshotV1 { GeneratedAt = source.GeneratedAt.ToString("O", CultureInfo.InvariantCulture), Partial = source.Partial };
        if (source.Revision is { } revision)
        {
            result.Revision = revision;
        }

        return result;
    }

    private static C.RegistrySnapshot FromWire(W.RegistrySnapshotV1 source) => new()
    {
        GeneratedAt = DateTimeOffset.Parse(source.GeneratedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        Revision = source.HasRevision ? source.Revision : null,
        Partial = source.Partial,
    };

    private static W.ServiceReferenceV1 ToWire(C.ServiceReference source) => new() { Name = source.Name, Version = source.Version };

    private static C.ServiceReference FromWire(W.ServiceReferenceV1 source) => new() { Name = source.Name, Version = source.Version };

    private static W.ServiceV1 ToWire(C.ServiceDefinition source)
    {
        var result = new W.ServiceV1 { Id = ToWire(source.Id), Availability = ToWire(source.Availability) };
        result.Processes.Add(source.Processes.Select(ToWire));
        result.Queryables.Add(source.Queryables.Select(ToWire));
        return result;
    }

    private static C.ServiceDefinition FromWire(W.ServiceV1 source) => new()
    {
        Id = FromWire(Required(source.Id, nameof(source.Id))),
        Availability = FromWire(Required(source.Availability, nameof(source.Availability))),
        Processes = [.. source.Processes.Select(FromWire)],
        Queryables = [.. source.Queryables.Select(FromWire)],
    };

    private static W.AvailabilityV1 ToWire(C.AvailabilityDefinition source) => new() { Status = source.Status };

    private static C.AvailabilityDefinition FromWire(W.AvailabilityV1 source) => new() { Status = source.Status };

    private static W.ProcessV1 ToWire(C.ProcessDefinition source)
    {
        var result = new W.ProcessV1 { Id = source.Id, EntryPoint = source.EntryPoint };
        if (source.DisplayName is { } name)
        {
            result.DisplayName = name;
        }

        if (source.Description is { } description)
        {
            result.Description = description;
        }

        result.InitialSteps.Add(source.InitialSteps);
        result.Steps.Add(source.Steps.Select(ToWire));
        result.Bindings.Add(source.Bindings.Select(ToWire));
        return result;
    }

    private static C.ProcessDefinition FromWire(W.ProcessV1 source) => new()
    {
        Id = source.Id,
        DisplayName = source.HasDisplayName ? source.DisplayName : null,
        Description = source.HasDescription ? source.Description : null,
        EntryPoint = source.EntryPoint,
        InitialSteps = [.. source.InitialSteps],
        Steps = [.. source.Steps.Select(FromWire)],
        Bindings = [.. source.Bindings.Select(FromWire)],
    };

    private static W.StepV1 ToWire(C.StepDefinition source)
    {
        var result = new W.StepV1
        {
            Id = source.Id,
            Availability = ToWire(source.Availability),
            Behavior = ToWire(source.Behavior),
        };
        if (source.DisplayName is { } name)
        {
            result.DisplayName = name;
        }

        if (source.Description is { } description)
        {
            result.Description = description;
        }

        if (source.Access is { } access)
        {
            result.Access = ToWire(access);
        }

        if (source.Result is { } output)
        {
            result.Result = ToWire(output);
        }

        result.Inputs.Add(source.Inputs.Select(ToWire));
        result.Bindings.Add(source.Bindings.Select(ToWire));
        return result;
    }

    private static C.StepDefinition FromWire(W.StepV1 source) => new()
    {
        Id = source.Id,
        DisplayName = source.HasDisplayName ? source.DisplayName : null,
        Description = source.HasDescription ? source.Description : null,
        Availability = FromWire(Required(source.Availability, nameof(source.Availability))),
        Behavior = FromWire(Required(source.Behavior, nameof(source.Behavior))),
        Access = source.Access is null ? null : FromWire(source.Access),
        Inputs = [.. source.Inputs.Select(FromWire)],
        Result = source.Result is null ? null : FromWire(source.Result),
        Bindings = [.. source.Bindings.Select(FromWire)],
    };

    private static W.StepAvailabilityV1 ToWire(C.StepAvailabilityDefinition source)
    {
        var result = new W.StepAvailabilityV1();
        result.DependsOn.Add(source.DependsOn);
        result.AvailableAfter.Add(source.AvailableAfter);
        result.AvailableUntil.Add(source.AvailableUntil);
        return result;
    }

    private static C.StepAvailabilityDefinition FromWire(W.StepAvailabilityV1 source) => new()
    {
        DependsOn = [.. source.DependsOn],
        AvailableAfter = [.. source.AvailableAfter],
        AvailableUntil = [.. source.AvailableUntil],
    };

    private static W.StepBehaviorV1 ToWire(C.StepBehaviorDefinition source) => new()
    {
        Purpose = source.Purpose,
        Repeatable = source.Repeatable,
        Destructive = source.Destructive,
        External = source.External,
        RequiresConfirmation = source.RequiresConfirmation,
    };

    private static C.StepBehaviorDefinition FromWire(W.StepBehaviorV1 source) => new()
    {
        Purpose = source.Purpose,
        Repeatable = source.Repeatable,
        Destructive = source.Destructive,
        External = source.External,
        RequiresConfirmation = source.RequiresConfirmation,
    };

    private static W.QueryableV1 ToWire(C.QueryableDefinition source)
    {
        var result = new W.QueryableV1 { Id = source.Id };
        if (source.DisplayName is { } name)
        {
            result.DisplayName = name;
        }

        if (source.Description is { } description)
        {
            result.Description = description;
        }

        if (source.DataSourceDescription is { } dataSource)
        {
            result.DataSourceDescription = dataSource;
        }

        if (source.Access is { } access)
        {
            result.Access = ToWire(access);
        }

        if (source.Result is { } output)
        {
            result.Result = ToWire(output);
        }

        if (source.Paging is { } paging)
        {
            result.Paging = ToWire(paging);
        }

        result.Fields.Add(source.Fields.Select(ToWire));
        result.Parameters.Add(source.Parameters.Select(ToWire));
        result.Views.Add(source.Views.Select(ToWire));
        result.Bindings.Add(source.Bindings.Select(ToWire));
        return result;
    }

    private static C.QueryableDefinition FromWire(W.QueryableV1 source) => new()
    {
        Id = source.Id,
        DisplayName = source.HasDisplayName ? source.DisplayName : null,
        Description = source.HasDescription ? source.Description : null,
        DataSourceDescription = source.HasDataSourceDescription ? source.DataSourceDescription : null,
        Access = source.Access is null ? null : FromWire(source.Access),
        Fields = [.. source.Fields.Select(FromWire)],
        Parameters = [.. source.Parameters.Select(FromWire)],
        Result = source.Result is null ? null : FromWire(source.Result),
        Paging = source.Paging is null ? null : FromWire(source.Paging),
        Views = [.. source.Views.Select(FromWire)],
        Bindings = [.. source.Bindings.Select(FromWire)],
    };

    private static W.QueryableViewV1 ToWire(C.QueryableViewDefinition source)
    {
        var result = new W.QueryableViewV1 { Id = source.Id, Result = ToWire(source.Result) };
        if (source.DisplayName is { } name)
        {
            result.DisplayName = name;
        }

        if (source.Description is { } description)
        {
            result.Description = description;
        }

        if (source.Access is { } access)
        {
            result.Access = ToWire(access);
        }

        if (source.Paging is { } paging)
        {
            result.Paging = ToWire(paging);
        }

        result.Parameters.Add(source.Parameters.Select(ToWire));
        result.Bindings.Add(source.Bindings.Select(ToWire));
        return result;
    }

    private static C.QueryableViewDefinition FromWire(W.QueryableViewV1 source) => new()
    {
        Id = source.Id,
        DisplayName = source.HasDisplayName ? source.DisplayName : null,
        Description = source.HasDescription ? source.Description : null,
        Access = source.Access is null ? null : FromWire(source.Access),
        Parameters = [.. source.Parameters.Select(FromWire)],
        Result = FromWire(Required(source.Result, nameof(source.Result))),
        Paging = source.Paging is null ? null : FromWire(source.Paging),
        Bindings = [.. source.Bindings.Select(FromWire)],
    };

    private static W.QueryResultV1 ToWire(C.QueryResultDefinition source) => new() { Kind = source.Kind, ItemSchema = ToWire(source.ItemSchema) };

    private static C.QueryResultDefinition FromWire(W.QueryResultV1 source) => new()
    {
        Kind = source.Kind,
        ItemSchema = FromWire(Required(source.ItemSchema, nameof(source.ItemSchema))),
    };

    private static W.PagingV1 ToWire(C.PagingDefinition source)
    {
        var result = new W.PagingV1 { DefaultPageSize = source.DefaultPageSize, MaximumPageSize = source.MaximumPageSize };
        result.DefaultSort.Add(source.DefaultSort.Select(ToWire));
        return result;
    }

    private static C.PagingDefinition FromWire(W.PagingV1 source) => new()
    {
        DefaultPageSize = source.DefaultPageSize,
        MaximumPageSize = source.MaximumPageSize,
        DefaultSort = [.. source.DefaultSort.Select(FromWire)],
    };

    private static W.SortV1 ToWire(C.SortDefinition source) => new() { Field = source.Field, Direction = source.Direction };

    private static C.SortDefinition FromWire(W.SortV1 source) => new() { Field = source.Field, Direction = source.Direction };

    private static W.AccessV1 ToWire(C.AccessDefinition source)
    {
        var result = new W.AccessV1 { Mode = source.Mode };
        result.Requirements.Add(source.Requirements.Select(ToWire));
        return result;
    }

    private static C.AccessDefinition FromWire(W.AccessV1 source) => new()
    {
        Mode = source.Mode,
        Requirements = [.. source.Requirements.Select(FromWire)],
    };

    private static W.AccessRequirementV1 ToWire(C.AccessRequirement source)
    {
        var result = new W.AccessRequirementV1 { Type = source.Type, Match = source.Match };
        if (source.Namespace is { } ns)
        {
            result.Namespace = ns;
        }

        result.Values.Add(source.Values);
        return result;
    }

    private static C.AccessRequirement FromWire(W.AccessRequirementV1 source) => new()
    {
        Type = source.Type,
        Namespace = source.HasNamespace ? source.Namespace : null,
        Values = [.. source.Values],
        Match = source.Match,
    };

    private static W.BindingV1 ToWire(C.BindingDefinition source)
    {
        var result = new W.BindingV1 { Transport = source.Transport, Operation = source.Operation };
        if (source.Http is { } http)
        {
            result.Http = ToWire(http);
        }

        if (source.Grpc is { } grpc)
        {
            result.Grpc = ToWire(grpc);
        }

        return result;
    }

    private static C.BindingDefinition FromWire(W.BindingV1 source) => new()
    {
        Transport = source.Transport,
        Operation = source.Operation,
        Http = source.Http is null ? null : FromWire(source.Http),
        Grpc = source.Grpc is null ? null : FromWire(source.Grpc),
    };

    private static W.HttpBindingV1 ToWire(C.HttpBindingDefinition source) => new() { Method = source.Method, Path = source.Path };

    private static C.HttpBindingDefinition FromWire(W.HttpBindingV1 source) => new() { Method = source.Method, Path = source.Path };

    private static W.GrpcBindingV1 ToWire(C.GrpcBindingDefinition source) => new() { Service = source.Service, Method = source.Method };

    private static C.GrpcBindingDefinition FromWire(W.GrpcBindingV1 source) => new() { Service = source.Service, Method = source.Method };

    private static W.RouteV1 ToWire(C.RouteDefinition source)
    {
        var result = new W.RouteV1 { Service = ToWire(source.Service) };
        result.Transports.Add(source.Transports.Select(ToWire));
        return result;
    }

    private static C.RouteDefinition FromWire(W.RouteV1 source) => new()
    {
        Service = FromWire(Required(source.Service, nameof(source.Service))),
        Transports = [.. source.Transports.Select(FromWire)],
    };

    private static W.TransportRouteV1 ToWire(C.TransportRouteDefinition source)
    {
        var result = new W.TransportRouteV1 { Transport = source.Transport };
        if (source.Http is { } http)
        {
            result.Http = ToWire(http);
        }

        return result;
    }

    private static C.TransportRouteDefinition FromWire(W.TransportRouteV1 source) => new()
    {
        Transport = source.Transport,
        Http = source.Http is null ? null : FromWire(source.Http),
    };

    private static W.HttpRouteV1 ToWire(C.HttpRouteDefinition source) => new() { BasePath = source.BasePath };

    private static C.HttpRouteDefinition FromWire(W.HttpRouteV1 source) => new() { BasePath = source.BasePath };

    private static W.ValueV1 ToWire(C.ValueDefinition source)
    {
        var result = new W.ValueV1 { Id = source.Id, Presence = ToWire(source.Presence), Schema = ToWire(source.Schema) };
        if (source.DisplayName is { } name)
        {
            result.DisplayName = name;
        }

        if (source.Description is { } description)
        {
            result.Description = description;
        }

        if (source.Prompt is { } prompt)
        {
            result.Prompt = prompt;
        }

        if (source.ValueSource is { } valueSource)
        {
            result.ValueSource = ToWire(valueSource);
        }

        if (source.Notice is { } notice)
        {
            result.Notice = ToWire(notice);
        }

        if (source.Capabilities is { } capabilities)
        {
            result.Capabilities = ToWire(capabilities);
        }

        result.Classifications.Add(source.Classifications.Select(ToWire));
        return result;
    }

    private static C.ValueDefinition FromWire(W.ValueV1 source) => new()
    {
        Id = source.Id,
        DisplayName = source.HasDisplayName ? source.DisplayName : null,
        Description = source.HasDescription ? source.Description : null,
        Prompt = source.HasPrompt ? source.Prompt : null,
        Presence = FromWire(Required(source.Presence, nameof(source.Presence))),
        Schema = FromWire(Required(source.Schema, nameof(source.Schema))),
        ValueSource = source.ValueSource is null ? null : FromWire(source.ValueSource),
        Notice = source.Notice is null ? null : FromWire(source.Notice),
        Capabilities = source.Capabilities is null ? null : FromWire(source.Capabilities),
        Classifications = [.. source.Classifications.Select(FromWire)],
    };

    private static W.PresenceV1 ToWire(C.PresenceDefinition source) => new() { Required = source.Required, Nullable = source.Nullable };

    private static C.PresenceDefinition FromWire(W.PresenceV1 source) => new() { Required = source.Required, Nullable = source.Nullable };

    private static W.ValueSchemaV1 ToWire(C.ValueSchema source)
    {
        var result = new W.ValueSchemaV1 { Type = source.Type, PropertiesPresent = source.Properties is not null };
        if (source.Nullable is { } nullable)
        {
            result.Nullable = nullable;
        }

        if (source.Format is { } format)
        {
            result.Format = format;
        }

        if (source.MinLength is { } minLength)
        {
            result.MinLength = minLength;
        }

        if (source.MaxLength is { } maxLength)
        {
            result.MaxLength = maxLength;
        }

        if (source.Pattern is { } pattern)
        {
            result.Pattern = pattern;
        }

        ApplyLimits(source, result);

        if (source.Items is { } items)
        {
            result.Items = ToWire(items);
        }

        if (source.Properties is { } properties)
        {
            result.Properties.Add(properties.ToDictionary(item => item.Key, item => ToWire(item.Value), StringComparer.Ordinal));
        }

        if (source.AdditionalProperties is { } additional)
        {
            result.AdditionalProperties = ToWire(additional);
        }

        result.AllowedValues.Add(source.AllowedValues.Select(ToWire));
        result.DeniedValues.Add(source.DeniedValues.Select(ToWire));
        return result;
    }

    private static void ApplyLimits(C.ValueSchema source, W.ValueSchemaV1 result)
    {
        if (source.Minimum is { } minimum)
        {
            result.Minimum = minimum.ToString(CultureInfo.InvariantCulture);
        }

        if (source.Maximum is { } maximum)
        {
            result.Maximum = maximum.ToString(CultureInfo.InvariantCulture);
        }

        if (source.ExclusiveMinimum is { } exclusiveMinimum)
        {
            result.ExclusiveMinimum = exclusiveMinimum.ToString(CultureInfo.InvariantCulture);
        }

        if (source.ExclusiveMaximum is { } exclusiveMaximum)
        {
            result.ExclusiveMaximum = exclusiveMaximum.ToString(CultureInfo.InvariantCulture);
        }

        if (source.MinItems is { } minItems)
        {
            result.MinItems = minItems;
        }

        if (source.MaxItems is { } maxItems)
        {
            result.MaxItems = maxItems;
        }
    }

    private static C.ValueSchema FromWire(W.ValueSchemaV1 source) => new()
    {
        Type = source.Type,
        Nullable = source.HasNullable ? source.Nullable : null,
        Format = source.HasFormat ? source.Format : null,
        MinLength = source.HasMinLength ? source.MinLength : null,
        MaxLength = source.HasMaxLength ? source.MaxLength : null,
        Pattern = source.HasPattern ? source.Pattern : null,
        Minimum = source.HasMinimum ? Decimal(source.Minimum) : null,
        Maximum = source.HasMaximum ? Decimal(source.Maximum) : null,
        ExclusiveMinimum = source.HasExclusiveMinimum ? Decimal(source.ExclusiveMinimum) : null,
        ExclusiveMaximum = source.HasExclusiveMaximum ? Decimal(source.ExclusiveMaximum) : null,
        MinItems = source.HasMinItems ? source.MinItems : null,
        MaxItems = source.HasMaxItems ? source.MaxItems : null,
        Items = source.Items is null ? null : FromWire(source.Items),
        Properties = source.PropertiesPresent ? source.Properties.ToDictionary(item => item.Key, item => FromWire(item.Value), StringComparer.Ordinal) : null,
        AdditionalProperties = source.AdditionalProperties is null ? null : FromWire(source.AdditionalProperties),
        AllowedValues = [.. source.AllowedValues.Select(FromWire)],
        DeniedValues = [.. source.DeniedValues.Select(FromWire)],
    };

    private static decimal Decimal(string value) => decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static W.AllowedValueV1 ToWire(C.AllowedValueDefinition source)
    {
        var result = new W.AllowedValueV1 { Kind = source.Kind };
        if (source.StringValue is { } text)
        {
            result.StringValue = text;
        }

        if (source.NumericValue is { } number)
        {
            result.NumericValue = number.ToString(CultureInfo.InvariantCulture);
        }

        if (source.BooleanValue is { } boolean)
        {
            result.BooleanValue = boolean;
        }

        if (source.Id is { } id)
        {
            result.Id = id;
        }

        if (source.DisplayName is { } name)
        {
            result.DisplayName = name;
        }

        if (source.Description is { } description)
        {
            result.Description = description;
        }

        return result;
    }

    private static C.AllowedValueDefinition FromWire(W.AllowedValueV1 source) => new()
    {
        Kind = source.Kind,
        StringValue = source.HasStringValue ? source.StringValue : null,
        NumericValue = source.HasNumericValue ? Decimal(source.NumericValue) : null,
        BooleanValue = source.HasBooleanValue ? source.BooleanValue : null,
        Id = source.HasId ? source.Id : null,
        DisplayName = source.HasDisplayName ? source.DisplayName : null,
        Description = source.HasDescription ? source.Description : null,
    };

    private static W.ValueSourceV1 ToWire(C.ValueSourceDefinition source) => new() { Kind = source.Kind, Lookup = ToWire(source.Lookup) };

    private static C.ValueSourceDefinition FromWire(W.ValueSourceV1 source) => new()
    {
        Kind = source.Kind,
        Lookup = FromWire(Required(source.Lookup, nameof(source.Lookup))),
    };

    private static W.LookupSourceV1 ToWire(C.LookupSourceDefinition source)
    {
        var result = new W.LookupSourceV1
        {
            Service = ToWire(source.Service),
            Queryable = source.Queryable,
            ValueField = source.ValueField,
            Group = source.Group,
        };
        if (source.View is { } view)
        {
            result.View = view;
        }

        result.DisplayFields.Add(source.DisplayFields);
        return result;
    }

    private static C.LookupSourceDefinition FromWire(W.LookupSourceV1 source) => new()
    {
        Service = FromWire(Required(source.Service, nameof(source.Service))),
        Queryable = source.Queryable,
        View = source.HasView ? source.View : null,
        ValueField = source.ValueField,
        DisplayFields = [.. source.DisplayFields],
        Group = source.Group,
    };

    private static W.NoticeV1 ToWire(C.NoticeDefinition source) => new() { Code = source.Code, Message = source.Message };

    private static C.NoticeDefinition FromWire(W.NoticeV1 source) => new() { Code = source.Code, Message = source.Message };

    private static W.FieldCapabilitiesV1 ToWire(C.FieldCapabilities source) => new()
    {
        Filter = source.Filter is null ? null : ToWire(source.Filter),
        Search = source.Search is null ? null : ToWire(source.Search),
        Sort = source.Sort is null ? null : ToWire(source.Sort),
    };

    private static C.FieldCapabilities FromWire(W.FieldCapabilitiesV1 source) => new()
    {
        Filter = source.Filter is null ? null : FromWire(source.Filter),
        Search = source.Search is null ? null : FromWire(source.Search),
        Sort = source.Sort is null ? null : FromWire(source.Sort),
    };

    private static W.FilterCapabilityV1 ToWire(C.FilterCapability source)
    {
        var result = new W.FilterCapabilityV1();
        result.Operators.Add(source.Operators);
        return result;
    }

    private static C.FilterCapability FromWire(W.FilterCapabilityV1 source) => new() { Operators = [.. source.Operators] };

    private static W.SearchCapabilityV1 ToWire(C.SearchCapability source) => new() { Priority = source.Priority, Match = source.Match };

    private static C.SearchCapability FromWire(W.SearchCapabilityV1 source) => new() { Priority = source.Priority, Match = source.Match };

    private static W.SortCapabilityV1 ToWire(C.SortCapability source)
    {
        var result = new W.SortCapabilityV1();
        result.Directions.Add(source.Directions);
        return result;
    }

    private static C.SortCapability FromWire(W.SortCapabilityV1 source) => new() { Directions = [.. source.Directions] };

    private static W.ClassificationV1 ToWire(C.ClassificationDefinition source) => new() { Namespace = source.Namespace, Code = source.Code };

    private static C.ClassificationDefinition FromWire(W.ClassificationV1 source) => new() { Namespace = source.Namespace, Code = source.Code };

    private static W.RegistryServiceAvailabilityV1 ToWire(C.RegistryServiceAvailability source)
    {
        var result = new W.RegistryServiceAvailabilityV1
        {
            Service = ToWire(source.Service),
            IsCurrent = source.IsCurrent,
            Availability = ToWire(source.Availability),
        };
        result.Routing.Add(source.Routing.Select(ToWire));
        return result;
    }

    private static C.RegistryServiceAvailability FromWire(W.RegistryServiceAvailabilityV1 source) => new()
    {
        Service = FromWire(Required(source.Service, nameof(source.Service))),
        IsCurrent = source.IsCurrent,
        Availability = FromWire(Required(source.Availability, nameof(source.Availability))),
        Routing = [.. source.Routing.Select(FromWire)],
    };

    private static W.RegistryServiceStatusV1 ToWire(C.RegistryServiceStatus source)
    {
        var result = new W.RegistryServiceStatusV1
        {
            Service = ToWire(source.Service),
            IsCurrent = source.IsCurrent,
            Availability = ToWire(source.Availability),
            ReadyInstances = source.ReadyInstances,
            UnknownInstances = source.UnknownInstances,
        };
        result.Routing.Add(source.Routing.Select(ToWire));
        result.Instances.Add(source.Instances.Select(ToWire));
        return result;
    }

    private static C.RegistryServiceStatus FromWire(W.RegistryServiceStatusV1 source) => new()
    {
        Service = FromWire(Required(source.Service, nameof(source.Service))),
        IsCurrent = source.IsCurrent,
        Availability = FromWire(Required(source.Availability, nameof(source.Availability))),
        Routing = [.. source.Routing.Select(FromWire)],
        ReadyInstances = source.ReadyInstances,
        UnknownInstances = source.UnknownInstances,
        Instances = [.. source.Instances.Select(FromWire)],
    };

    private static W.RegistryInstanceStatusV1 ToWire(C.RegistryInstanceStatus source) => new()
    {
        InstanceId = source.InstanceId.ToString("D"),
        State = source.State,
        LastHeartbeatUtc = source.LastHeartbeatUtc.ToString("O", CultureInfo.InvariantCulture),
    };

    private static C.RegistryInstanceStatus FromWire(W.RegistryInstanceStatusV1 source) => new()
    {
        InstanceId = Guid.Parse(source.InstanceId),
        State = source.State,
        LastHeartbeatUtc = DateTimeOffset.Parse(source.LastHeartbeatUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
    };

    private static W.RegistryDiagnosticsV1 ToWire(C.RegistryDiagnostics source)
    {
        var result = new W.RegistryDiagnosticsV1();
        result.Errors.Add(source.Errors.Select(ToWire));
        result.MissingServices.Add(source.MissingServices.Select(ToWire));
        return result;
    }

    private static C.RegistryDiagnostics FromWire(W.RegistryDiagnosticsV1 source) => new()
    {
        Errors = [.. source.Errors.Select(FromWire)],
        MissingServices = [.. source.MissingServices.Select(FromWire)],
    };

    private static W.RegistryErrorV1 ToWire(C.RegistryError source)
    {
        var result = new W.RegistryErrorV1 { Code = source.Code, Source = source.Source };
        if (source.Message is { } message)
        {
            result.Message = message;
        }

        return result;
    }

    private static C.RegistryError FromWire(W.RegistryErrorV1 source) => new()
    {
        Code = source.Code,
        Source = source.Source,
        Message = source.HasMessage ? source.Message : null,
    };

    private static W.MissingServiceV1 ToWire(C.MissingServiceDefinition source)
    {
        var result = new W.MissingServiceV1 { Service = ToWire(source.Service), Reason = source.Reason };
        if (source.Message is { } message)
        {
            result.Message = message;
        }

        return result;
    }

    private static C.MissingServiceDefinition FromWire(W.MissingServiceV1 source) => new()
    {
        Service = FromWire(Required(source.Service, nameof(source.Service))),
        Reason = source.Reason,
        Message = source.HasMessage ? source.Message : null,
    };

    private static W.MissingServiceReferenceV1 ToWire(C.MissingServiceReference source)
    {
        var result = new W.MissingServiceReferenceV1 { Name = source.Name };
        if (source.Version is { } version)
        {
            result.Version = version;
        }

        return result;
    }

    private static C.MissingServiceReference FromWire(W.MissingServiceReferenceV1 source) => new()
    {
        Name = source.Name,
        Version = source.HasVersion ? source.Version : null,
    };

    private static T Required<T>(T? value, string name) where T : class =>
        value ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
            $"Missing Registry V1 {name} in the gRPC response.");
}

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Kaleido.Exceptions;
using C = Kaleido.Contracts.Registry.V1;
using W = Kaleido.Registry.Grpc.V1;

namespace Kaleido.Registry.Grpc.IntegrationTests;

public sealed class RegistryV1ProtoInteropTests
{
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static TheoryData<Type, MessageDescriptor> ContractShapes => new()
    {
        { typeof(C.RegistryDocument), W.RegistryDocumentV1.Descriptor },
        { typeof(C.RegistryContractDescriptor), W.RegistryContractV1.Descriptor },
        { typeof(C.RegistrySnapshot), W.RegistrySnapshotV1.Descriptor },
        { typeof(C.ServiceReference), W.ServiceReferenceV1.Descriptor },
        { typeof(C.ServiceDefinition), W.ServiceV1.Descriptor },
        { typeof(C.AvailabilityDefinition), W.AvailabilityV1.Descriptor },
        { typeof(C.ProcessDefinition), W.ProcessV1.Descriptor },
        { typeof(C.StepDefinition), W.StepV1.Descriptor },
        { typeof(C.StepAvailabilityDefinition), W.StepAvailabilityV1.Descriptor },
        { typeof(C.StepBehaviorDefinition), W.StepBehaviorV1.Descriptor },
        { typeof(C.QueryableDefinition), W.QueryableV1.Descriptor },
        { typeof(C.QueryableViewDefinition), W.QueryableViewV1.Descriptor },
        { typeof(C.QueryResultDefinition), W.QueryResultV1.Descriptor },
        { typeof(C.PagingDefinition), W.PagingV1.Descriptor },
        { typeof(C.SortDefinition), W.SortV1.Descriptor },
        { typeof(C.AccessDefinition), W.AccessV1.Descriptor },
        { typeof(C.AccessRequirement), W.AccessRequirementV1.Descriptor },
        { typeof(C.BindingDefinition), W.BindingV1.Descriptor },
        { typeof(C.HttpBindingDefinition), W.HttpBindingV1.Descriptor },
        { typeof(C.GrpcBindingDefinition), W.GrpcBindingV1.Descriptor },
        { typeof(C.RouteDefinition), W.RouteV1.Descriptor },
        { typeof(C.TransportRouteDefinition), W.TransportRouteV1.Descriptor },
        { typeof(C.HttpRouteDefinition), W.HttpRouteV1.Descriptor },
        { typeof(C.ValueDefinition), W.ValueV1.Descriptor },
        { typeof(C.PresenceDefinition), W.PresenceV1.Descriptor },
        { typeof(C.ValueSchema), W.ValueSchemaV1.Descriptor },
        { typeof(C.AllowedValueDefinition), W.AllowedValueV1.Descriptor },
        { typeof(C.ValueSourceDefinition), W.ValueSourceV1.Descriptor },
        { typeof(C.LookupSourceDefinition), W.LookupSourceV1.Descriptor },
        { typeof(C.NoticeDefinition), W.NoticeV1.Descriptor },
        { typeof(C.FieldCapabilities), W.FieldCapabilitiesV1.Descriptor },
        { typeof(C.FilterCapability), W.FilterCapabilityV1.Descriptor },
        { typeof(C.SearchCapability), W.SearchCapabilityV1.Descriptor },
        { typeof(C.SortCapability), W.SortCapabilityV1.Descriptor },
        { typeof(C.ClassificationDefinition), W.ClassificationV1.Descriptor },
        { typeof(C.RegistryDiagnostics), W.RegistryDiagnosticsV1.Descriptor },
        { typeof(C.RegistryError), W.RegistryErrorV1.Descriptor },
        { typeof(C.MissingServiceDefinition), W.MissingServiceV1.Descriptor },
        { typeof(C.MissingServiceReference), W.MissingServiceReferenceV1.Descriptor },
        { typeof(C.RegistryRegistration), W.RegistryRegistrationV1.Descriptor },
        { typeof(C.RegistryHeartbeat), W.RegistryHeartbeatRequestV1.Descriptor },
        { typeof(C.RegistryLease), W.RegistryLeaseV1.Descriptor },
        { typeof(C.RegistryAvailabilityDocument), W.RegistryAvailabilityV1.Descriptor },
        { typeof(C.RegistryServiceAvailability), W.RegistryServiceAvailabilityV1.Descriptor },
        { typeof(C.RegistryStatusDocument), W.RegistryStatusV1.Descriptor },
        { typeof(C.RegistryServiceStatus), W.RegistryServiceStatusV1.Descriptor },
        { typeof(C.RegistryInstanceStatus), W.RegistryInstanceStatusV1.Descriptor },
        { typeof(C.RegistryErrorResponse), W.RegistryErrorResponseV1.Descriptor },
    };

    [Theory]
    [MemberData(nameof(ContractShapes))]
    public void EveryV1Member_HasATypedProtobufField(Type contract, MessageDescriptor proto)
    {
        var fields = proto.Fields.InFieldNumberOrder().Select(field => field.JsonName).ToHashSet(StringComparer.Ordinal);
        foreach (var property in contract.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            Assert.Contains(JsonNamingPolicy.CamelCase.ConvertName(property.Name), fields);
        }
    }

    [Theory]
    [InlineData("minimal-registry-v1.json")]
    [InlineData("complete-registry-v1.json")]
    [InlineData("prior-authorization-registry-v1.json")]
    public void PublishedV1Fixtures_SurviveAProtobufRoundTrip(string file)
    {
        var source = JsonSerializer.Deserialize<C.RegistryDocument>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)), WireOptions)
            ?? throw new InvalidOperationException("V1 fixture did not deserialize.");
        var mapper = new RegistryV1ProtoMapper();

        var encoded = mapper.ToWire(source).ToByteArray();
        var decoded = mapper.FromWire(W.RegistryDocumentV1.Parser.ParseFrom(encoded));

        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(source, WireOptions),
            JsonSerializer.SerializeToElement(decoded, WireOptions)), file);
    }

    [Fact]
    public void CentralRegistration_PreservesEveryPublishedCapabilityAndRoute()
    {
        var fixture = JsonSerializer.Deserialize<C.RegistryDocument>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "complete-registry-v1.json")), WireOptions)
            ?? throw new InvalidOperationException("V1 fixture did not deserialize.");
        var service = fixture.Services[0];
        var registration = new C.RegistryRegistration
        {
            Contract = fixture.Contract,
            Service = service.Id,
            BuildVersion = "1.2.3",
            InstanceId = Guid.Parse("b64fbd42-dccc-4057-9f87-2f8d262a0b90"),
            Processes = service.Processes,
            Queryables = service.Queryables,
            Routing = [fixture.Routing[0]],
        };
        var mapper = new RegistryV1ProtoMapper();

        var decoded = mapper.FromWire(W.RegistryRegistrationV1.Parser.ParseFrom(mapper.ToWire(registration).ToByteArray()));

        AssertSameV1(registration, decoded);
    }

    [Fact]
    public void CentralHeartbeatDeregisterAndLease_PreserveIdsAndOffsets()
    {
        var mapper = new RegistryV1ProtoMapper();
        var contract = new C.RegistryContractDescriptor { Name = C.RegistryContractNames.Registry, Version = C.RegistryContractNames.Version };
        var instanceId = Guid.Parse("b64fbd42-dccc-4057-9f87-2f8d262a0b90");
        var heartbeat = new C.RegistryHeartbeat { Contract = contract, Healthy = false };
        var decodedHeartbeat = mapper.FromWire(W.RegistryHeartbeatRequestV1.Parser.ParseFrom(mapper.ToWire(heartbeat, instanceId).ToByteArray()));
        Assert.Equal(instanceId, decodedHeartbeat.InstanceId);
        AssertSameV1(heartbeat, decodedHeartbeat.Heartbeat);

        var deregister = mapper.FromWire(W.RegistryDeregisterRequestV1.Parser.ParseFrom(mapper.ToWire(contract, instanceId).ToByteArray()));
        Assert.Equal(instanceId, deregister.InstanceId);
        AssertSameV1(contract, deregister.Contract);

        var lease = new C.RegistryLease
        {
            Contract = contract,
            InstanceId = instanceId,
            HeartbeatIntervalMilliseconds = 1234,
            LeaseUntilUtc = new DateTimeOffset(2026, 12, 5, 11, 30, 0, TimeSpan.FromHours(-5)),
        };
        AssertSameV1(lease, mapper.FromWire(W.RegistryLeaseV1.Parser.ParseFrom(mapper.ToWire(lease).ToByteArray())));
    }

    [Fact]
    public void CentralAvailabilityAndStatus_PreserveNullRevisionsAndInstances()
    {
        var mapper = new RegistryV1ProtoMapper();
        var contract = new C.RegistryContractDescriptor { Name = C.RegistryContractNames.Registry, Version = C.RegistryContractNames.Version };
        var service = new C.ServiceReference { Name = "clinic", Version = "1" };
        var route = new C.RouteDefinition { Service = service, Transports = [new C.TransportRouteDefinition { Transport = "grpc" }] };
        var availability = new C.RegistryAvailabilityDocument
        {
            Contract = contract,
            Snapshot = new C.RegistrySnapshot { GeneratedAt = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero), Revision = null },
            AvailabilityIntervalMilliseconds = 5000,
            Services = [new C.RegistryServiceAvailability
            {
                Service = service,
                IsCurrent = true,
                Availability = new C.AvailabilityDefinition { Status = C.RegistryAvailabilityNames.Available },
                Routing = [route],
            }],
        };
        var wire = mapper.ToWire(availability);
        Assert.False(wire.HasCapabilitiesRevision);
        AssertSameV1(availability, mapper.FromWire(W.RegistryAvailabilityV1.Parser.ParseFrom(wire.ToByteArray())));
        availability = availability with { CapabilitiesRevision = "capabilities-2", Snapshot = availability.Snapshot with { Revision = "availability-2" } };
        AssertSameV1(availability, mapper.FromWire(W.RegistryAvailabilityV1.Parser.ParseFrom(mapper.ToWire(availability).ToByteArray())));

        var status = new C.RegistryStatusDocument
        {
            Contract = contract,
            Snapshot = new C.RegistrySnapshot { GeneratedAt = availability.Snapshot.GeneratedAt, Revision = "status-3" },
            Services = [new C.RegistryServiceStatus
            {
                Service = service,
                IsCurrent = true,
                Availability = new C.AvailabilityDefinition { Status = C.RegistryAvailabilityNames.Available },
                Routing = [route],
                ReadyInstances = 1,
                UnknownInstances = 2,
                Instances = [new C.RegistryInstanceStatus
                {
                    InstanceId = Guid.Parse("b64fbd42-dccc-4057-9f87-2f8d262a0b90"),
                    State = "ready",
                    LastHeartbeatUtc = new DateTimeOffset(2026, 12, 5, 11, 30, 0, TimeSpan.FromHours(-5)),
                }],
            }],
        };
        AssertSameV1(status, mapper.FromWire(W.RegistryStatusV1.Parser.ParseFrom(mapper.ToWire(status).ToByteArray())));
    }

    [Fact]
    public void CentralErrors_PreserveOptionalMessages()
    {
        var response = new C.RegistryErrorResponse
        {
            Contract = new C.RegistryContractDescriptor { Name = C.RegistryContractNames.Registry, Version = C.RegistryContractNames.Version },
            Errors = [new C.RegistryError { Code = "invalid", Source = "registry" },
                new C.RegistryError { Code = "unknown", Source = "clinic", Message = "unavailable" }],
        };
        var mapper = new RegistryV1ProtoMapper();
        AssertSameV1(response, mapper.FromWire(W.RegistryErrorResponseV1.Parser.ParseFrom(mapper.ToWire(response).ToByteArray())));
        Assert.Equal(7, W.KaleidoControlRegistry.Descriptor.Methods.Count);
    }

    private static void AssertSameV1<T>(T expected, T actual) =>
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected, WireOptions),
            JsonSerializer.SerializeToElement(actual, WireOptions)));

    [Fact]
    public void EmptyObjectMapAndOptionalFalse_RetainTheirPresence()
    {
        var schema = new C.ValueSchema
        {
            Type = "object",
            Nullable = false,
            Properties = new Dictionary<string, C.ValueDefinition>(),
        };
        var source = new C.RegistryDocument
        {
            Contract = new C.RegistryContractDescriptor { Name = C.RegistryContractNames.Registry, Version = C.RegistryContractNames.Version },
            Snapshot = new C.RegistrySnapshot { GeneratedAt = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(-5)) },
            Diagnostics = new C.RegistryDiagnostics(),
            Services = [new C.ServiceDefinition
            {
                Id = new C.ServiceReference { Name = "clinic", Version = "1" },
                Availability = new C.AvailabilityDefinition { Status = C.RegistryAvailabilityNames.NotReported },
                Queryables = [new C.QueryableDefinition
                {
                    Id = "Catalog",
                    Fields = [new C.ValueDefinition
                    {
                        Id = "Map",
                        Presence = new C.PresenceDefinition { Required = false, Nullable = false },
                        Schema = schema,
                    }],
                }],
            }],
        };
        var mapper = new RegistryV1ProtoMapper();
        var serialized = mapper.ToWire(source);
        var field = serialized.Services[0].Queryables[0].Fields[0].Schema;
        Assert.True(field.PropertiesPresent);
        Assert.True(field.HasNullable);
        Assert.False(field.Nullable);

        var decoded = mapper.FromWire(W.RegistryDocumentV1.Parser.ParseFrom(serialized.ToByteArray()));
        var restored = decoded.Services[0].Queryables[0].Fields[0].Schema;
        Assert.NotNull(restored.Properties);
        Assert.Empty(restored.Properties);
        Assert.False(restored.Nullable);
        Assert.Equal(source.Snapshot.GeneratedAt, decoded.Snapshot.GeneratedAt);
    }

    [Fact]
    public void MissingRequiredWireContract_FailsClosed()
    {
        var failure = Assert.Throws<KaleidoFrameworkException>(() => new RegistryV1ProtoMapper().FromWire(new W.RegistryDocumentV1()));
        Assert.Equal(FrameworkErrorCodes.TypeMismatch, failure.Code);
    }

    [Fact]
    public void LocalRegistryProto_UsesItsCapabilityOwnedServiceName() =>
        Assert.Equal("kaleido.registry.v1.KaleidoLocalRegistry", W.KaleidoLocalRegistry.Descriptor.FullName);
}

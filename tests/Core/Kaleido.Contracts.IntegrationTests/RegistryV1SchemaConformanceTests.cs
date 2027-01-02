using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Json.Schema;

namespace Kaleido.Contracts.IntegrationTests;

public sealed class RegistryV1SchemaConformanceTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly JsonSchema Schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(Fixtures, "registry.schema.json")));

    [Fact]
    public void Schema_IsValidDraft202012()
    {
        var result = MetaSchemas.Draft202012.Evaluate(JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "registry.schema.json"))));

        Assert.True(result.IsValid, JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData("minimal-registry-v1.json")]
    [InlineData("complete-registry-v1.json")]
    [InlineData("prior-authorization-registry-v1.json")]
    public void Example_IsAcceptedBySchemaAndRoundTripsThroughTheContract(string file)
    {
        var text = File.ReadAllText(Path.Combine(Fixtures, file));
        var evaluation = Schema.Evaluate(JsonNode.Parse(text));
        Assert.True(evaluation.IsValid, JsonSerializer.Serialize(evaluation));

        var model = JsonSerializer.Deserialize<Registry.V1.RegistryDocument>(text, WireOptions);
        Assert.NotNull(model);
        using var original = JsonDocument.Parse(text);
        Assert.True(JsonElement.DeepEquals(original.RootElement, JsonSerializer.SerializeToElement(model, WireOptions)));
    }

    [Fact]
    public void PublicRecordsAndSchemaDefinitions_HaveTheSameNamedMembersAndValueKinds()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "registry.schema.json")));
        var definitions = document.RootElement.GetProperty("$defs");
        var types = typeof(Registry.V1.RegistryDocument).Assembly.GetExportedTypes()
            .Where(type => type.IsClass && type.IsSealed && !type.IsAbstract && type.Namespace == "Kaleido.Contracts.Registry.V1")
            .ToArray();

        Assert.Equal(types.Length, definitions.EnumerateObject().Count());
        foreach (var type in types)
        {
            var name = DefinitionName(type, definitions);
            Assert.True(definitions.TryGetProperty(name, out var definition), $"No schema definition for {type.Name}.");
            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            var names = properties.Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            var declared = definition.GetProperty("properties").EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Assert.Equal(names, declared);

            var required = definition.TryGetProperty("required", out var requiredProperties)
                ? requiredProperties.EnumerateArray()
                    .Select(value => value.GetString() ?? throw new InvalidOperationException("A required field name cannot be null."))
                    .ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in properties)
            {
                var wireName = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                if (property.IsDefined(typeof(RequiredMemberAttribute)))
                {
                    Assert.Contains(wireName, required);
                }

                AssertShape(property.PropertyType, definition.GetProperty("properties").GetProperty(wireName), definitions);
            }
        }
    }

    [Fact]
    public void ControlDocuments_UseTheSameSchemaDefinitionsAsTheirPublicRecords()
    {
        var contract = new Registry.V1.RegistryContractDescriptor
        {
            Name = Registry.V1.RegistryContractNames.Registry,
            Version = Registry.V1.RegistryContractNames.Version,
        };
        var snapshot = new Registry.V1.RegistrySnapshot
        {
            GeneratedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        };
        var instanceId = Guid.Parse("9e8e8520-343d-4f21-b1b1-05e166e5aa53");
        var service = new Registry.V1.ServiceReference { Name = "intake", Version = "1" };
        var availability = new Registry.V1.AvailabilityDefinition { Status = Registry.V1.RegistryAvailabilityNames.Available };
        var instance = new Registry.V1.RegistryInstanceStatus
        {
            InstanceId = instanceId,
            State = "ready",
            LastHeartbeatUtc = snapshot.GeneratedAt,
        };
        object[] documents =
        [
            new Registry.V1.RegistryRegistration
            {
                Contract = contract,
                Service = service,
                BuildVersion = "build-1",
                InstanceId = instanceId,
            },
            new Registry.V1.RegistryHeartbeat { Contract = contract, Healthy = true },
            new Registry.V1.RegistryLease
            {
                Contract = contract,
                InstanceId = instanceId,
                HeartbeatIntervalMilliseconds = 1000,
                LeaseUntilUtc = snapshot.GeneratedAt.AddMinutes(1),
            },
            new Registry.V1.RegistryStatusDocument
            {
                Contract = contract,
                Snapshot = snapshot,
                Services = [new Registry.V1.RegistryServiceStatus
                {
                    Service = service,
                    IsCurrent = true,
                    Availability = availability,
                    ReadyInstances = 1,
                    Instances = [instance],
                }],
            },
            new Registry.V1.RegistryAvailabilityDocument
            {
                Contract = contract,
                Snapshot = snapshot,
                AvailabilityIntervalMilliseconds = 1000,
                Services = [new Registry.V1.RegistryServiceAvailability
                {
                    Service = service,
                    IsCurrent = true,
                    Availability = availability,
                }],
            },
            new Registry.V1.RegistryErrorResponse { Contract = contract },
        ];

        foreach (var document in documents)
        {
            var schemaDocument = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "registry.schema.json")))
                ?? throw new InvalidOperationException("Registry schema is empty.");
            schemaDocument["$ref"] = $"#/$defs/{document.GetType().Name}";
            var schema = JsonSchema.FromText(schemaDocument.ToJsonString());
            var wire = JsonSerializer.SerializeToNode(document, document.GetType(), WireOptions);
            var evaluation = schema.Evaluate(wire);

            Assert.True(evaluation.IsValid, $"{document.GetType().Name}: {JsonSerializer.Serialize(evaluation)}");
            Assert.NotNull(JsonSerializer.Deserialize(wire?.ToJsonString() ?? throw new InvalidOperationException("No serialized control document."), document.GetType(), WireOptions));
        }
    }

    [Fact]
    public void RegistryV1_ExposesOnlyFlatHttpBindingsAndNoTransportRouting()
    {
        foreach (var type in new[]
        {
            typeof(Registry.V1.RegistryDocument),
            typeof(Registry.V1.RegistryRegistration),
            typeof(Registry.V1.RegistryServiceStatus),
            typeof(Registry.V1.RegistryServiceAvailability),
        })
        {
            Assert.Null(type.GetProperty("Routing"));
        }

        var binding = typeof(Registry.V1.BindingDefinition);
        Assert.Null(binding.GetProperty("Transport"));
        Assert.Null(binding.GetProperty("Http"));
        Assert.Null(binding.GetProperty("Grpc"));
        Assert.NotNull(binding.GetProperty("Method"));
        Assert.NotNull(binding.GetProperty("Path"));
    }

    [Fact]
    public void UnsupportedProtocolVersion_IsRejectedByTheDocumentSchema()
    {
        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "minimal-registry-v1.json")))
            ?? throw new InvalidOperationException("Minimal Registry example is empty.");
        document["contract"]?["version"] = "2.0";
        Assert.False(Schema.Evaluate(document).IsValid);
    }

    [Fact]
    public void InvalidPublishedValueShapes_AreRejectedByTheDocumentSchema()
    {
        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "complete-registry-v1.json")))
            ?? throw new InvalidOperationException("Complete Registry example is empty.");
        var schema = document["services"]?[0]?["processes"]?[0]?["steps"]?[0]?["inputs"]?[0]?["schema"]
            ?? throw new InvalidOperationException("Expected example input schema is missing.");
        schema["type"] = "array";
        Assert.False(Schema.Evaluate(document).IsValid);
    }

    [Fact]
    public void IncorrectScalarChoiceKind_IsRejectedByTheDocumentSchema()
    {
        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "complete-registry-v1.json")))
            ?? throw new InvalidOperationException("Complete Registry example is empty.");
        var allowed = document["services"]?[0]?["processes"]?[0]?["steps"]?[0]?["inputs"]?[4]?["schema"]?["allowedValues"]?[0]
            ?? throw new InvalidOperationException("Expected scalar choice is missing.");
        allowed["stringValue"] = "not the integer value";
        Assert.False(Schema.Evaluate(document).IsValid);
    }

    [Fact]
    public void UnannotatedValue_OmitsItemTypeWithDefaultWebSerialization()
    {
        var value = new Registry.V1.ValueDefinition
        {
            Id = "name",
            Presence = new Registry.V1.PresenceDefinition { Required = false, Nullable = false },
            Schema = new Registry.V1.ValueSchema { Type = "string" },
        };
        var wire = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

        Assert.False(wire.TryGetProperty("itemType", out _));
    }

    [Fact]
    public void UnknownInputItemType_IsRejectedByTheDocumentSchema()
    {
        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "complete-registry-v1.json")))
            ?? throw new InvalidOperationException("Complete Registry example is empty.");
        var input = document["services"]?[0]?["processes"]?[0]?["steps"]?[0]?["inputs"]?[1]
            ?? throw new InvalidOperationException("Example input is missing.");
        input["itemType"] = "unknown";
        Assert.False(Schema.Evaluate(document).IsValid);
    }

    [Fact]
    public void RemovedTransportFields_AreRejectedByTheDocumentSchema()
    {
        var empty = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "minimal-registry-v1.json")))
            ?? throw new InvalidOperationException("Minimal Registry example is empty.");
        empty["routing"] = new JsonArray();
        Assert.False(Schema.Evaluate(empty).IsValid);

        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "complete-registry-v1.json")))
            ?? throw new InvalidOperationException("Complete Registry example is empty.");
        var binding = document["services"]?[0]?["processes"]?[0]?["steps"]?[0]?["bindings"]?[0]?.AsObject()
            ?? throw new InvalidOperationException("Example process step has no binding.");
        binding["transport"] = "grpc";
        Assert.False(Schema.Evaluate(document).IsValid);
        Assert.True(binding.Remove("transport"));
        binding["grpc"] = new JsonObject { ["service"] = "kaleido.grpc.v1.KaleidoProcess", ["method"] = "Execute" };
        Assert.False(Schema.Evaluate(document).IsValid);
    }

    private static string DefinitionName(Type type, JsonElement definitions)
    {
        if (definitions.TryGetProperty(type.Name, out _))
        {
            return type.Name;
        }

        return type.Name switch
        {
            nameof(Registry.V1.RegistryContractDescriptor) => "Contract",
            nameof(Registry.V1.RegistrySnapshot) => "Snapshot",
            nameof(Registry.V1.RegistryDiagnostics) => "Diagnostics",
            nameof(Registry.V1.LookupSourceDefinition) => "Lookup",
            _ => type.Name[..^"Definition".Length],
        };
    }

    private static void AssertShape(Type propertyType, JsonElement schema, JsonElement definitions)
    {
        var type = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            Assert.Equal($"#/$defs/{DefinitionName(type, definitions)}", reference.GetString());
            return;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            Assert.Equal("array", schema.GetProperty("type").GetString());
            AssertShape(type.GetGenericArguments()[0], schema.GetProperty("items"), definitions);
            return;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
        {
            Assert.Equal(typeof(string), type.GetGenericArguments()[0]);
            Assert.Equal("object", schema.GetProperty("type").GetString());
            AssertShape(type.GetGenericArguments()[1], schema.GetProperty("additionalProperties"), definitions);
            return;
        }

        if (type == typeof(string))
        {
            Assert.True(schema.TryGetProperty("type", out var kind) && kind.GetString() == "string"
                || schema.TryGetProperty("enum", out _) || schema.TryGetProperty("const", out _));
            if (schema.TryGetProperty("enum", out var choices))
            {
                Assert.All(choices.EnumerateArray(), choice => Assert.Equal(JsonValueKind.String, choice.ValueKind));
            }

            if (schema.TryGetProperty("const", out var constant))
            {
                Assert.Equal(JsonValueKind.String, constant.ValueKind);
            }

            return;
        }

        Assert.Equal(type switch
        {
            _ when type == typeof(bool) => "boolean",
            _ when type == typeof(int) || type == typeof(long) => "integer",
            _ when type == typeof(decimal) => "number",
            _ when type == typeof(Guid) || type == typeof(DateTimeOffset) => "string",
            _ => throw new InvalidOperationException($"Unexpected contract member type: {type}"),
        }, schema.GetProperty("type").GetString());
        if (type == typeof(Guid) || type == typeof(DateTimeOffset))
        {
            Assert.Equal(type == typeof(Guid) ? "uuid" : "date-time", schema.GetProperty("format").GetString());
        }
    }
}

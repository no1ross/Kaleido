using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Registry.UnitTests;

public sealed class RegistryV1DefinitionValidatorTests : Kaleido.UnitTests.SutFixture
{
    private static RegistryV1DefinitionValidator CreateSut() => new();

    [Fact]
    public void Validate_CaseOnlyDuplicateQueryableIds_RejectsTheCatalog()
    {
        var service = Service(queryables: [new QueryableDefinition { Id = "Orders" }, new QueryableDefinition { Id = "orders" }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_DanglingProcessStepId_RejectsTheCatalog()
    {
        var service = Service(processes: [new ProcessDefinition { Id = "intake", InitialSteps = ["missing"] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_RuleOnAnUnrelatedType_RejectsTheCatalog()
    {
        var field = Value("active", new ValueSchema { Type = "boolean", MinLength = 1 });
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [field] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_NestedMemberKeyMustEqualItsV1Id()
    {
        var field = Value("order", new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition> { ["orderId"] = Value("otherId", new ValueSchema { Type = "string" }) },
        });
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [field] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_DefaultPagingSort_RequiresAnAdvertisedDirection()
    {
        var service = Service(queryables: [new QueryableDefinition
        {
            Id = "orders",
            Fields = [Value("orderId", new ValueSchema { Type = "string" })],
            Paging = new PagingDefinition
            {
                DefaultPageSize = 10,
                MaximumPageSize = 25,
                DefaultSort = [new SortDefinition { Field = "orderId", Direction = "ascending" }],
            },
        }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_QueryableFieldsAndBindings_AreDistinctContractMembers()
    {
        var field = Value("orderId", new ValueSchema { Type = "string" }) with
        {
            Capabilities = new FieldCapabilities { Sort = new SortCapability { Directions = ["ascending"] } },
        };
        var service = Service(queryables: [new QueryableDefinition
        {
            Id = "orders",
            Fields = [field],
            Paging = new PagingDefinition
            {
                DefaultPageSize = 10,
                MaximumPageSize = 25,
                DefaultSort = [new SortDefinition { Field = "orderId", Direction = "ascending" }],
            },
        }]);

        CreateSut().Validate(service);

        Assert.Equal("orderId", Assert.Single(Assert.Single(service.Queryables).Fields).Id);
        Assert.Empty(Assert.Single(service.Queryables).Bindings);
    }

    [Fact]
    public void Validate_ExclusiveLowerBoundCannotExcludeTheOnlyInteger()
    {
        var value = Value("count", new ValueSchema { Type = "integer", Minimum = 1, Maximum = 1, ExclusiveMinimum = 1 });
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_NumericRuleOnBinaryValue_RejectsTheCatalog()
    {
        var value = Value("attachment", new ValueSchema { Type = "binary", ExclusiveMinimum = 1 });
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_NonNullableValueCannotAdvertiseNullAsAllowed()
    {
        var value = Value("status", new ValueSchema
        {
            Type = "string",
            AllowedValues = [new AllowedValueDefinition { Kind = "null" }],
        });
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_CyclicDescription_RejectsTheCatalog()
    {
        var properties = new Dictionary<string, ValueDefinition>();
        var schema = new ValueSchema { Type = "object", Properties = properties };
        properties["self"] = Value("self", schema);
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [Value("root", schema)] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_InvalidServiceIdentity_RejectsTheCatalog()
    {
        var service = Service() with { Id = new ServiceReference { Name = "Invalid", Version = "1" } };

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_UnknownAvailability_RejectsTheCatalog()
    {
        var service = Service() with { Availability = new AvailabilityDefinition { Status = "sometimes" } };

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_PatternWithoutPortableRuntimeEvaluator_RejectsTheCatalog()
    {
        var value = Value("code", new ValueSchema { Type = "string", Pattern = "^[A-Z]+$" });
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_UnknownAccessMode_RejectsTheCatalog()
    {
        var service = Service(queryables: [new QueryableDefinition
        {
            Id = "orders",
            Access = new AccessDefinition { Mode = "everyone" },
        }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_UnrecognizedFilterOperator_RejectsTheCatalog()
    {
        var field = Value("orderId", new ValueSchema { Type = "string" }) with
        {
            Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["teleport"] } },
        };
        var service = Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [field] }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_DuplicateInitialStepReferences_RejectsTheCatalog()
    {
        var service = Service(processes: [new ProcessDefinition
        {
            Id = "intake",
            InitialSteps = ["start", "START"],
            Steps = [Step("start")],
        }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    [Fact]
    public void Validate_CircularStepPrerequisites_RejectsTheCatalog()
    {
        var service = Service(processes: [new ProcessDefinition
        {
            Id = "intake",
            Steps = [Step("first", ["second"]), Step("second", ["first"])],
        }]);

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
    }

    private static StepDefinition Step(string id, IReadOnlyList<string>? dependencies = null) => new()
    {
        Id = id,
        Availability = new StepAvailabilityDefinition { DependsOn = dependencies ?? [] },
        Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
    };

    private static ServiceDefinition Service(
        IReadOnlyList<ProcessDefinition>? processes = null,
        IReadOnlyList<QueryableDefinition>? queryables = null) =>
        new()
        {
            Id = new ServiceReference { Name = "catalog", Version = "1" },
            Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            Processes = processes ?? [],
            Queryables = queryables ?? [],
        };

    private static ValueDefinition Value(string id, ValueSchema schema) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = false, Nullable = false },
        Schema = schema,
    };
}

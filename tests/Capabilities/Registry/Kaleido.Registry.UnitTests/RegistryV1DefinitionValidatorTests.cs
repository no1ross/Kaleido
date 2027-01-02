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

    [Theory]
    [InlineData(RegistryAvailabilityNames.NotReported)]
    [InlineData(RegistryAvailabilityNames.Available)]
    [InlineData(RegistryAvailabilityNames.Degraded)]
    [InlineData(RegistryAvailabilityNames.Unknown)]
    [InlineData(RegistryAvailabilityNames.Unavailable)]
    public void Validate_PublishedServiceStatuses_AreAccepted(string status) =>
        CreateSut().Validate(Service() with { Availability = new AvailabilityDefinition { Status = status } });

    [Theory]
    [InlineData("missing-id")]
    [InlineData("missing-name")]
    [InlineData("missing-version")]
    [InlineData("missing-availability")]
    [InlineData("missing-status")]
    [InlineData("missing-processes")]
    [InlineData("missing-queryables")]
    public void Validate_IncompleteService_RejectsInvalidRegistration(string scenario)
    {
        var service = scenario switch
        {
            "missing-id" => Service() with { Id = null! },
            "missing-name" => Service() with { Id = new ServiceReference { Name = null!, Version = "1" } },
            "missing-version" => Service() with { Id = new ServiceReference { Name = "catalog", Version = "" } },
            "missing-availability" => Service() with { Availability = null! },
            "missing-status" => Service() with { Availability = new AvailabilityDefinition { Status = null! } },
            "missing-processes" => Service() with { Processes = null! },
            _ => Service() with { Queryables = null! },
        };

        RejectsInvalidRegistration(service);
    }

    [Theory]
    [InlineData("duplicate-process")]
    [InlineData("blank-process")]
    [InlineData("blank-queryable")]
    [InlineData("duplicate-step")]
    [InlineData("missing-steps")]
    [InlineData("missing-initials")]
    [InlineData("blank-initial")]
    [InlineData("missing-dependency")]
    [InlineData("missing-predecessor")]
    [InlineData("missing-limit")]
    [InlineData("duplicate-dependency")]
    [InlineData("duplicate-predecessor")]
    [InlineData("duplicate-limit")]
    [InlineData("self-cycle")]
    [InlineData("after-cycle")]
    [InlineData("mixed-cycle")]
    [InlineData("missing-availability")]
    [InlineData("missing-behavior")]
    [InlineData("unknown-purpose")]
    [InlineData("missing-inputs")]
    [InlineData("missing-dependencies")]
    [InlineData("missing-after")]
    [InlineData("missing-until")]
    [InlineData("information-input")]
    [InlineData("information-initial")]
    public void Validate_InvalidProcessGraphOrStep_RejectsInvalidRegistration(string scenario)
    {
        var start = Step("start");
        var process = new ProcessDefinition { Id = "intake", Steps = [start], InitialSteps = ["start"] };
        var service = scenario switch
        {
            "duplicate-process" => Service(processes: [process, process with { Id = "INTAKE" }]),
            "blank-process" => Service(processes: [process with { Id = " " }]),
            _ => Service(processes: [scenario switch
            {
                "duplicate-step" => process with { Steps = [start, start with { Id = "START" }] },
                "missing-steps" => process with { Steps = null! },
                "missing-initials" => process with { InitialSteps = null! },
                "blank-initial" => process with { InitialSteps = [" "] },
                "missing-dependency" => process with { Steps = [start with { Availability = start.Availability with { DependsOn = ["absent"] } }] },
                "missing-predecessor" => process with { Steps = [start with { Availability = start.Availability with { AvailableAfter = ["absent"] } }] },
                "missing-limit" => process with { Steps = [start with { Availability = start.Availability with { AvailableUntil = ["absent"] } }] },
                "duplicate-dependency" => process with { Steps = [start with { Availability = start.Availability with { DependsOn = ["next", "NEXT"] } }, Step("next")] },
                "duplicate-predecessor" => process with { Steps = [start with { Availability = start.Availability with { AvailableAfter = ["next", "NEXT"] } }, Step("next")] },
                "duplicate-limit" => process with { Steps = [start with { Availability = start.Availability with { AvailableUntil = ["next", "NEXT"] } }, Step("next")] },
                "self-cycle" => process with { Steps = [Step("start", ["START"])] },
                "after-cycle" => process with { Steps = [start with { Availability = start.Availability with { AvailableAfter = ["next"] } }, Step("next", ["start"])] },
                "mixed-cycle" => process with { Steps = [Step("start", ["next"]), Step("next") with { Availability = new StepAvailabilityDefinition { AvailableAfter = ["START"] } }] },
                "missing-availability" => process with { Steps = [start with { Availability = null! }] },
                "missing-behavior" => process with { Steps = [start with { Behavior = null! }] },
                "unknown-purpose" => process with { Steps = [start with { Behavior = new StepBehaviorDefinition { Purpose = "decision" } }] },
                "missing-inputs" => process with { Steps = [start with { Inputs = null! }] },
                "missing-dependencies" => process with { Steps = [start with { Availability = start.Availability with { DependsOn = null! } }] },
                "missing-after" => process with { Steps = [start with { Availability = start.Availability with { AvailableAfter = null! } }] },
                "missing-until" => process with { Steps = [start with { Availability = start.Availability with { AvailableUntil = null! } }] },
                "information-input" => process with { InitialSteps = [], Steps = [start with { Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Information }, Inputs = [Value("answer", new ValueSchema { Type = "string" })] }] },
                "information-initial" => process with { Steps = [start with { Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Information } }] },
                _ => process,
            }], queryables: scenario == "blank-queryable" ? [new QueryableDefinition { Id = " " }] : []),
        };

        RejectsInvalidRegistration(service);
    }

    [Fact]
    public void Validate_ValidCaseInsensitiveStepReferencesAndAcyclicGraph_AreAccepted()
    {
        var start = Step("start") with { Result = Value("receipt", new ValueSchema { Type = "string" }) };
        var finish = Step("finish", ["START"]) with
        {
            Availability = new StepAvailabilityDefinition { DependsOn = ["START"], AvailableAfter = ["start"], AvailableUntil = ["end"] },
            Inputs = [Value("comment", new ValueSchema { Type = "string" })],
        };
        var information = Step("end") with { Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Information } };
        CreateSut().Validate(Service(processes: [new ProcessDefinition { Id = "intake", InitialSteps = ["START"], Steps = [start, finish, information] }]));
    }

    [Theory]
    [InlineData("unspecified")]
    [InlineData("anonymous")]
    [InlineData("authenticated")]
    public void Validate_UnrestrictedAccessWithoutRequirements_IsAccepted(string mode) =>
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Access = new AccessDefinition { Mode = mode } }]));

    [Theory]
    [InlineData("role", "any", null)]
    [InlineData("role", "all", null)]
    [InlineData("policy-reference", "any", "orders")]
    [InlineData("policy-reference", "all", "orders")]
    public void Validate_RestrictedRoleAndPolicyRequirements_AreAccepted(string type, string match, string? scope)
    {
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements = [new AccessRequirement { Type = type, Match = match, Namespace = scope, Values = ["reader", "writer"] }],
        };
        CreateSut().Validate(Service(processes: [new ProcessDefinition { Id = "intake", Steps = [Step("start") with { Access = access }] }],
            queryables: [new QueryableDefinition
            {
                Id = "orders", Access = access,
                Views = [new QueryableViewDefinition { Id = "summary", Access = access, Result = Result(new ValueSchema { Type = "string" }) }],
            }]));
    }

    [Theory]
    [InlineData("missing-requirements")]
    [InlineData("restricted-empty")]
    [InlineData("anonymous-with-role")]
    [InlineData("unknown-kind")]
    [InlineData("unknown-match")]
    [InlineData("empty-values")]
    [InlineData("blank-value")]
    [InlineData("policy-without-namespace")]
    [InlineData("role-with-namespace")]
    public void Validate_InconsistentAccess_RejectsInvalidRegistration(string scenario)
    {
        var role = new AccessRequirement { Type = "role", Match = "any", Values = ["reader"] };
        var access = scenario switch
        {
            "missing-requirements" => new AccessDefinition { Mode = "restricted", Requirements = null! },
            "restricted-empty" => new AccessDefinition { Mode = "restricted" },
            "anonymous-with-role" => new AccessDefinition { Mode = "anonymous", Requirements = [role] },
            _ => new AccessDefinition
            {
                Mode = "restricted",
                Requirements = [scenario switch
            {
                "unknown-kind" => role with { Type = "claim" },
                "unknown-match" => role with { Match = "none" },
                "empty-values" => role with { Values = [] },
                "blank-value" => role with { Values = [" "] },
                "policy-without-namespace" => role with { Type = "policy-reference" },
                _ => role with { Namespace = "orders" },
            }]
            },
        };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Access = access }]));
    }

    [Theory]
    [InlineData("missing-fields")]
    [InlineData("missing-parameters")]
    [InlineData("missing-views")]
    [InlineData("duplicate-fields")]
    [InlineData("duplicate-parameters")]
    [InlineData("duplicate-views")]
    [InlineData("missing-view-result")]
    [InlineData("missing-view-parameters")]
    [InlineData("invalid-direct-result")]
    [InlineData("invalid-view-result")]
    [InlineData("invalid-view-parameter")]
    public void Validate_IncompleteQueryableOrView_RejectsInvalidRegistration(string scenario)
    {
        var field = Value("name", new ValueSchema { Type = "string" });
        var view = new QueryableViewDefinition { Id = "summary", Result = Result(new ValueSchema { Type = "string" }) };
        var queryable = new QueryableDefinition { Id = "orders", Fields = [field], Views = [view] };
        queryable = scenario switch
        {
            "missing-fields" => queryable with { Fields = null! },
            "missing-parameters" => queryable with { Parameters = null! },
            "missing-views" => queryable with { Views = null! },
            "duplicate-fields" => queryable with { Fields = [field, field with { Id = "NAME" }] },
            "duplicate-parameters" => queryable with { Parameters = [field, field with { Id = "NAME" }] },
            "duplicate-views" => queryable with { Views = [view, view with { Id = "SUMMARY" }] },
            "missing-view-result" => queryable with { Views = [view with { Result = null! }] },
            "missing-view-parameters" => queryable with { Views = [view with { Parameters = null! }] },
            "invalid-direct-result" => queryable with { Result = Result(new ValueSchema { Type = "mystery" }) },
            "invalid-view-result" => queryable with { Views = [view with { Result = Result(new ValueSchema { Type = "mystery" }) }] },
            _ => queryable with { Views = [view with { Parameters = [field with { Presence = null! }] }] },
        };
        RejectsInvalidRegistration(Service(queryables: [queryable]));
    }

    [Theory]
    [InlineData("filter-empty")]
    [InlineData("filter-null")]
    [InlineData("filter-duplicate")]
    [InlineData("search-nontext")]
    [InlineData("search-match")]
    [InlineData("sort-empty")]
    [InlineData("sort-null")]
    [InlineData("sort-unknown")]
    [InlineData("sort-duplicate")]
    public void Validate_UnusableFieldCapabilities_RejectsInvalidRegistration(string scenario)
    {
        var schema = new ValueSchema { Type = scenario == "search-nontext" ? "integer" : "string" };
        var capabilities = scenario switch
        {
            "filter-empty" => new FieldCapabilities { Filter = new FilterCapability() },
            "filter-null" => new FieldCapabilities { Filter = new FilterCapability { Operators = null! } },
            "filter-duplicate" => new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals", "EQUALS"] } },
            "search-nontext" => new FieldCapabilities { Search = new SearchCapability { Match = "contains", Priority = 0 } },
            "search-match" => new FieldCapabilities { Search = new SearchCapability { Match = "fuzzy", Priority = 0 } },
            "sort-empty" => new FieldCapabilities { Sort = new SortCapability() },
            "sort-null" => new FieldCapabilities { Sort = new SortCapability { Directions = null! } },
            "sort-unknown" => new FieldCapabilities { Sort = new SortCapability { Directions = ["random"] } },
            _ => new FieldCapabilities { Sort = new SortCapability { Directions = ["ascending", "ASCENDING"] } },
        };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition
        {
            Id = "orders", Fields = [Value("name", schema) with { Capabilities = capabilities }],
        }]));
    }

    [Theory]
    [InlineData("equals")]
    [InlineData("notEquals")]
    [InlineData("greaterThan")]
    [InlineData("lessThan")]
    [InlineData("greaterThanOrEqual")]
    [InlineData("lessThanOrEqual")]
    [InlineData("contains")]
    [InlineData("notContains")]
    [InlineData("startsWith")]
    [InlineData("endsWith")]
    [InlineData("in")]
    [InlineData("notIn")]
    [InlineData("between")]
    [InlineData("notBetween")]
    [InlineData("isNull")]
    [InlineData("isNotNull")]
    [InlineData("isTrue")]
    [InlineData("isFalse")]
    public void Validate_PublishedFilterOperators_AreRecognized(string op) =>
        CreateSut().Validate(Service(queryables: [new QueryableDefinition
        {
            Id = "orders", Fields = [Value("name", new ValueSchema { Type = "string" }) with
            {
                Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = [op] } },
            }],
        }]));

    [Theory]
    [InlineData("exact")]
    [InlineData("startsWith")]
    [InlineData("endsWith")]
    [InlineData("contains")]
    public void Validate_TextSearchModes_AreRecognized(string match) =>
        CreateSut().Validate(Service(queryables: [new QueryableDefinition
        {
            Id = "orders", Fields = [Value("name", new ValueSchema { Type = "string" }) with
            {
                Capabilities = new FieldCapabilities { Search = new SearchCapability { Match = match, Priority = 0 } },
            }],
        }]));

    [Theory]
    [InlineData("nonpositive-default")]
    [InlineData("maximum-below-default")]
    [InlineData("missing-default-sort")]
    [InlineData("unknown-field")]
    [InlineData("unknown-direction")]
    [InlineData("unsortable-field")]
    public void Validate_InvalidDirectOrViewPaging_RejectsInvalidRegistration(string scenario)
    {
        var field = Value("name", new ValueSchema { Type = "string" }) with
        {
            Capabilities = new FieldCapabilities { Sort = new SortCapability { Directions = ["ascending", "descending"] } },
        };
        var paging = new PagingDefinition
        {
            DefaultPageSize = scenario == "nonpositive-default" ? 0 : 10,
            MaximumPageSize = scenario == "maximum-below-default" ? 9 : 25,
            DefaultSort = scenario == "missing-default-sort" ? null! : [new SortDefinition
            {
                Field = scenario == "unknown-field" ? "missing" : scenario == "unsortable-field" ? "other" : "name",
                Direction = scenario == "unknown-direction" ? "random" : "ascending",
            }],
        };
        var queryable = new QueryableDefinition
        {
            Id = "orders",
            Fields = [field, Value("other", new ValueSchema { Type = "string" })],
            Paging = paging,
        };
        RejectsInvalidRegistration(Service(queryables: [queryable]));
        RejectsInvalidRegistration(Service(queryables: [queryable with
        {
            Paging = null,
            Views = [new QueryableViewDefinition { Id = "summary", Result = Result(new ValueSchema { Type = "string" }), Paging = paging }],
        }]));
    }

    [Fact]
    public void Validate_ViewsCanPageIndependentlyUsingSourceFields()
    {
        var field = Value("name", new ValueSchema { Type = "string" }) with
        {
            Capabilities = new FieldCapabilities { Sort = new SortCapability { Directions = ["ascending", "descending"] } },
        };
        var paging = new PagingDefinition
        {
            DefaultPageSize = 10,
            MaximumPageSize = 20,
            DefaultSort = [new SortDefinition { Field = "NAME", Direction = "DESCENDING" }],
        };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition
        {
            Id = "orders", Fields = [field], Paging = paging,
            Result = Result(new ValueSchema { Type = "object", AdditionalProperties = new ValueSchema { Type = "string" } }),
            Views = [new QueryableViewDefinition
            {
                Id = "summary", Result = Result(new ValueSchema { Type = "string" }), Paging = paging,
                Parameters = [Value("prefix", new ValueSchema { Type = "string" })],
            }],
        }]));
    }

    [Theory]
    [InlineData("string")]
    [InlineData("boolean")]
    [InlineData("integer")]
    [InlineData("number")]
    [InlineData("binary")]
    [InlineData("array")]
    [InlineData("object")]
    [InlineData("map")]
    public void Validate_FiniteScalarArrayObjectAndMapShapes_AreAccepted(string shape)
    {
        var schema = shape switch
        {
            "string" => new ValueSchema { Type = "string", MinLength = 0, MaxLength = 8 },
            "boolean" => new ValueSchema { Type = "boolean" },
            "integer" => new ValueSchema { Type = "integer", Minimum = 0, Maximum = 5 },
            "number" => new ValueSchema { Type = "number", ExclusiveMinimum = 0, ExclusiveMaximum = 1 },
            "binary" => new ValueSchema { Type = "binary" },
            "array" => new ValueSchema { Type = "array", MinItems = 0, MaxItems = 2, Items = new ValueSchema { Type = "string", Nullable = true } },
            "object" => new ValueSchema
            {
                Type = "object",
                Properties = new Dictionary<string, ValueDefinition>
                {
                    ["id"] = Value("id", new ValueSchema { Type = "integer" }) with { Presence = new PresenceDefinition { Required = true, Nullable = false } },
                }
            },
            _ => new ValueSchema { Type = "object", AdditionalProperties = new ValueSchema { Type = "array", Items = new ValueSchema { Type = "number" } } },
        };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [Value("value", schema)] }]));
    }

    [Theory]
    [InlineData("negative-text")]
    [InlineData("negative-max-text")]
    [InlineData("inverted-text")]
    [InlineData("negative-items")]
    [InlineData("negative-max-items")]
    [InlineData("inverted-items")]
    [InlineData("missing-allowed")]
    [InlineData("missing-denied")]
    [InlineData("null-schema")]
    [InlineData("unknown-type")]
    [InlineData("text-on-integer")]
    [InlineData("numeric-on-string")]
    [InlineData("items-on-boolean")]
    [InlineData("choices-on-binary")]
    [InlineData("missing-array-items")]
    [InlineData("array-with-properties")]
    [InlineData("array-with-map")]
    [InlineData("array-with-choices")]
    [InlineData("empty-object")]
    [InlineData("object-with-items")]
    [InlineData("object-with-choices")]
    [InlineData("object-with-count")]
    [InlineData("cyclic-array")]
    [InlineData("cyclic-map")]
    public void Validate_UnenforceableValueShape_RejectsInvalidRegistration(string scenario)
    {
        var scalar = new ValueSchema { Type = "string" };
        var properties = new Dictionary<string, ValueDefinition>();
        var cycleProperties = new Dictionary<string, ValueDefinition>();
        var cycle = new ValueSchema { Type = "array", Items = new ValueSchema { Type = "object", Properties = cycleProperties } };
        cycleProperties["self"] = Value("self", cycle);
        var mapProperties = new Dictionary<string, ValueDefinition>();
        var mapCycle = new ValueSchema { Type = "object", Properties = mapProperties };
        mapProperties["self"] = Value("self", new ValueSchema { Type = "object", AdditionalProperties = mapCycle });
        var schema = scenario switch
        {
            "negative-text" => scalar with { MinLength = -1 },
            "negative-max-text" => scalar with { MaxLength = -1 },
            "inverted-text" => scalar with { MinLength = 3, MaxLength = 2 },
            "negative-items" => new ValueSchema { Type = "array", Items = scalar, MinItems = -1 },
            "negative-max-items" => new ValueSchema { Type = "array", Items = scalar, MaxItems = -1 },
            "inverted-items" => new ValueSchema { Type = "array", Items = scalar, MinItems = 2, MaxItems = 1 },
            "missing-allowed" => scalar with { AllowedValues = null! },
            "missing-denied" => scalar with { DeniedValues = null! },
            "unknown-type" => new ValueSchema { Type = "union" },
            "text-on-integer" => new ValueSchema { Type = "integer", MaxLength = 3 },
            "numeric-on-string" => scalar with { Minimum = 0 },
            "items-on-boolean" => new ValueSchema { Type = "boolean", MinItems = 0 },
            "choices-on-binary" => new ValueSchema { Type = "binary", AllowedValues = [new AllowedValueDefinition { Kind = "null" }] },
            "missing-array-items" => new ValueSchema { Type = "array" },
            "array-with-properties" => new ValueSchema { Type = "array", Items = scalar, Properties = properties },
            "array-with-map" => new ValueSchema { Type = "array", Items = scalar, AdditionalProperties = scalar },
            "array-with-choices" => new ValueSchema { Type = "array", Items = scalar, AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "a" }] },
            "empty-object" => new ValueSchema { Type = "object", Properties = properties },
            "object-with-items" => new ValueSchema { Type = "object", AdditionalProperties = scalar, Items = scalar },
            "object-with-choices" => new ValueSchema { Type = "object", AdditionalProperties = scalar, DeniedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "a" }] },
            "object-with-count" => new ValueSchema { Type = "object", AdditionalProperties = scalar, MinItems = 0 },
            "cyclic-array" => cycle,
            "cyclic-map" => mapCycle,
            _ => scalar,
        };
        var value = Value("value", schema);
        if (scenario == "null-schema")
        {
            value = value with { Schema = null! };
        }

        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]));
    }

    [Theory]
    [InlineData("string", "string", true)]
    [InlineData("integer", "integer", true)]
    [InlineData("number", "integer", true)]
    [InlineData("number", "number", true)]
    [InlineData("boolean", "boolean", true)]
    [InlineData("string", "null", true)]
    [InlineData("string", "null", false)]
    [InlineData("integer", "null", true)]
    [InlineData("integer", "null", false)]
    [InlineData("number", "null", true)]
    [InlineData("boolean", "null", true)]
    [InlineData("string", "integer", false)]
    [InlineData("integer", "number", false)]
    [InlineData("integer", "integer-fraction", false)]
    [InlineData("boolean", "string", false)]
    [InlineData("string", "string-with-number", false)]
    [InlineData("boolean", "boolean-with-text", false)]
    [InlineData("number", "number-with-text", false)]
    [InlineData("string", "null-with-value", false)]
    public void Validate_ExactScalarChoicesRespectTypeAndNullability(string type, string choiceKind, bool accepted)
    {
        var choice = choiceKind switch
        {
            "string" => new AllowedValueDefinition { Kind = "string", StringValue = "ready" },
            "integer" => new AllowedValueDefinition { Kind = "integer", NumericValue = 1 },
            "number" => new AllowedValueDefinition { Kind = "number", NumericValue = 1.5m },
            "boolean" => new AllowedValueDefinition { Kind = "boolean", BooleanValue = false },
            "integer-fraction" => new AllowedValueDefinition { Kind = "integer", NumericValue = 1.5m },
            "string-with-number" => new AllowedValueDefinition { Kind = "string", StringValue = "ready", NumericValue = 1 },
            "boolean-with-text" => new AllowedValueDefinition { Kind = "boolean", BooleanValue = true, StringValue = "yes" },
            "number-with-text" => new AllowedValueDefinition { Kind = "number", NumericValue = 1, StringValue = "one" },
            "null-with-value" => new AllowedValueDefinition { Kind = "null", StringValue = "null" },
            _ => new AllowedValueDefinition { Kind = "null" },
        };
        var value = Value("value", new ValueSchema { Type = type, Nullable = true, AllowedValues = [choice] }) with
        {
            Presence = new PresenceDefinition { Required = false, Nullable = choiceKind != "null" || accepted },
        };
        if (accepted)
        {
            CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]));
        }
        else
        {
            RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]));
        }
    }

    [Fact]
    public void Validate_DeniedChoicesAndNullableNestedValues_AreAccepted()
    {
        var schema = new ValueSchema
        {
            Type = "array",
            Items = new ValueSchema
            {
                Type = "string",
                Nullable = true,
                DeniedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "secret" }],
            },
        };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [Value("tags", schema)] }]));
    }

    [Theory]
    [InlineData("inverted-inclusive")]
    [InlineData("equal-exclusive-lower")]
    [InlineData("equal-exclusive-upper")]
    [InlineData("fractional-integer-gap")]
    [InlineData("exclusive-integer-gap")]
    public void Validate_EmptyNumericIntervals_RejectsInvalidRegistration(string scenario)
    {
        var schema = scenario switch
        {
            "inverted-inclusive" => new ValueSchema { Type = "number", Minimum = 2, Maximum = 1 },
            "equal-exclusive-lower" => new ValueSchema { Type = "number", ExclusiveMinimum = 1, Maximum = 1 },
            "equal-exclusive-upper" => new ValueSchema { Type = "number", Minimum = 1, ExclusiveMaximum = 1 },
            "fractional-integer-gap" => new ValueSchema { Type = "integer", Minimum = 1.1m, Maximum = 1.9m },
            _ => new ValueSchema { Type = "integer", ExclusiveMinimum = 1, ExclusiveMaximum = 2 },
        };

        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [Value("quantity", schema)] }]));
    }

    [Theory]
    [InlineData("inclusive-equal")]
    [InlineData("exclusive-with-integer")]
    [InlineData("tighter-inclusive")]
    [InlineData("tighter-exclusive")]
    [InlineData("lower-only")]
    [InlineData("upper-only")]
    public void Validate_NonemptyNumericIntervals_AreAccepted(string scenario)
    {
        var schema = scenario switch
        {
            "inclusive-equal" => new ValueSchema { Type = "integer", Minimum = 1, Maximum = 1 },
            "exclusive-with-integer" => new ValueSchema { Type = "integer", ExclusiveMinimum = 0, ExclusiveMaximum = 2 },
            "tighter-inclusive" => new ValueSchema { Type = "number", Minimum = 1, ExclusiveMinimum = 0, Maximum = 2, ExclusiveMaximum = 3 },
            "tighter-exclusive" => new ValueSchema { Type = "integer", Minimum = 0, ExclusiveMinimum = 1, Maximum = 4, ExclusiveMaximum = 4 },
            "lower-only" => new ValueSchema { Type = "integer", ExclusiveMinimum = 0 },
            _ => new ValueSchema { Type = "integer", ExclusiveMaximum = 2 },
        };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [Value("quantity", schema)] }]));
    }

    [Theory]
    [InlineData("integer", true)]
    [InlineData("integer", false)]
    [InlineData("number", true)]
    [InlineData("number", false)]
    public void Validate_ExclusiveDecimalExtremes_RejectEvenWithoutOppositeBound(string type, bool lower)
    {
        var schema = new ValueSchema
        {
            Type = type,
            ExclusiveMinimum = lower ? decimal.MaxValue : null,
            ExclusiveMaximum = lower ? null : decimal.MinValue,
        };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [Value("amount", schema)] }]));
    }

    [Theory]
    [InlineData("unspecified")]
    [InlineData("authenticated")]
    public void Validate_NonrestrictedAccessWithRequirements_RejectsInvalidRegistration(string mode)
    {
        var access = new AccessDefinition
        {
            Mode = mode,
            Requirements = [new AccessRequirement { Type = "role", Match = "all", Values = ["reader"] }],
        };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Access = access }]));
    }

    [Theory]
    [InlineData("policy-blank-namespace")]
    [InlineData("policy-empty-namespace")]
    [InlineData("null-values")]
    [InlineData("null-entry")]
    public void Validate_MalformedRequirementDetails_RejectsInvalidRegistration(string scenario)
    {
        var requirement = new AccessRequirement { Type = "role", Match = "any", Values = ["reader"] };
        requirement = scenario switch
        {
            "policy-blank-namespace" => requirement with { Type = "policy-reference", Namespace = " " },
            "policy-empty-namespace" => requirement with { Type = "policy-reference", Namespace = "" },
            "null-values" => requirement with { Values = null! },
            _ => requirement with { Values = [null!] },
        };
        var access = new AccessDefinition { Mode = "restricted", Requirements = [requirement] };
        RejectsInvalidRegistration(Service(processes: [new ProcessDefinition { Id = "intake", Steps = [Step("start") with { Access = access }] }]));
    }

    [Theory]
    [InlineData("missing-string-payload")]
    [InlineData("missing-integer-payload")]
    [InlineData("missing-number-payload")]
    [InlineData("missing-boolean-payload")]
    [InlineData("integer-with-boolean")]
    [InlineData("number-with-boolean")]
    [InlineData("unknown-choice")]
    [InlineData("schema-forbids-null")]
    [InlineData("denied-null-on-nonnullable-schema")]
    public void Validate_MalformedScalarChoices_RejectsInvalidRegistration(string scenario)
    {
        var type = scenario switch
        {
            "missing-integer-payload" or "integer-with-boolean" => "integer",
            "missing-number-payload" or "number-with-boolean" => "number",
            "missing-boolean-payload" => "boolean",
            _ => "string",
        };
        var choice = scenario switch
        {
            "missing-string-payload" => new AllowedValueDefinition { Kind = "string" },
            "missing-integer-payload" => new AllowedValueDefinition { Kind = "integer" },
            "missing-number-payload" => new AllowedValueDefinition { Kind = "number" },
            "missing-boolean-payload" => new AllowedValueDefinition { Kind = "boolean" },
            "integer-with-boolean" => new AllowedValueDefinition { Kind = "integer", NumericValue = 2, BooleanValue = false },
            "number-with-boolean" => new AllowedValueDefinition { Kind = "number", NumericValue = 2, BooleanValue = false },
            "unknown-choice" => new AllowedValueDefinition { Kind = "date", StringValue = "today" },
            _ => new AllowedValueDefinition { Kind = "null" },
        };
        var schema = new ValueSchema { Type = type, Nullable = scenario is not ("schema-forbids-null" or "denied-null-on-nonnullable-schema") };
        schema = scenario == "denied-null-on-nonnullable-schema"
            ? schema with { DeniedValues = [choice] }
            : schema with { AllowedValues = [choice] };
        var value = Value("value", schema) with { Presence = new PresenceDefinition { Required = false, Nullable = true } };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [value] }]));
    }

    [Theory]
    [InlineData("allowed")]
    [InlineData("denied")]
    public void Validate_NullChoicesWithUnspecifiedSchemaNullability_AreAccepted(string collection)
    {
        var choice = new AllowedValueDefinition { Kind = "null" };
        var schema = new ValueSchema
        {
            Type = "string",
            AllowedValues = collection == "allowed" ? [choice] : [],
            DeniedValues = collection == "denied" ? [choice] : [],
        };
        var value = Value("value", schema) with { Presence = new PresenceDefinition { Required = false, Nullable = true } };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [value] }]));
    }

    [Theory]
    [InlineData("ascending")]
    [InlineData("descending")]
    public void Validate_PagingSortUsesAdvertisedCaseInsensitiveDirection(string direction)
    {
        var field = Value("name", new ValueSchema { Type = "string" }) with
        {
            Capabilities = new FieldCapabilities
            {
                Filter = new FilterCapability { Operators = ["equals", "contains"] },
                Sort = new SortCapability { Directions = [direction] },
            },
        };
        var paging = new PagingDefinition
        {
            DefaultPageSize = 1,
            MaximumPageSize = 1,
            DefaultSort = [new SortDefinition { Field = "NAME", Direction = direction.ToUpperInvariant() }],
        };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [field], Paging = paging }]));
    }

    [Fact]
    public void Validate_EmptyDefaultSort_IsAccepted()
    {
        var paging = new PagingDefinition { DefaultPageSize = 1, MaximumPageSize = 1, DefaultSort = [] };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Paging = paging }]));
    }

    [Theory]
    [InlineData("array-item")]
    [InlineData("object-property")]
    [InlineData("object-map")]
    public void Validate_InvalidNestedSchemas_RejectsInvalidRegistration(string location)
    {
        var invalid = new ValueSchema { Type = "unknown" };
        var schema = location switch
        {
            "array-item" => new ValueSchema { Type = "array", Items = invalid },
            "object-property" => new ValueSchema { Type = "object", Properties = new Dictionary<string, ValueDefinition> { ["child"] = Value("child", invalid) } },
            _ => new ValueSchema { Type = "object", AdditionalProperties = invalid },
        };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Parameters = [Value("root", schema)] }]));
    }

    [Fact]
    public void Validate_ObjectWithPropertiesAndAdditionalPropertiesSharingSchema_IsAccepted()
    {
        var child = new ValueSchema { Type = "string", MaxLength = 5 };
        var schema = new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition> { ["name"] = Value("name", child) },
            AdditionalProperties = child,
        };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [Value("root", schema)] }]));
    }

    [Theory]
    [InlineData("dependency")]
    [InlineData("after")]
    [InlineData("until")]
    public void Validate_CaseInsensitiveReferencesToPublishedSteps_AreAccepted(string relation)
    {
        var availability = relation switch
        {
            "dependency" => new StepAvailabilityDefinition { DependsOn = ["START"] },
            "after" => new StepAvailabilityDefinition { AvailableAfter = ["START"] },
            _ => new StepAvailabilityDefinition { AvailableUntil = ["START"] },
        };
        var process = new ProcessDefinition
        {
            Id = "intake",
            InitialSteps = ["start"],
            Steps = [Step("start"), Step("finish") with { Availability = availability }],
        };
        CreateSut().Validate(Service(processes: [process]));
    }

    [Fact]
    public void Validate_SharedPrerequisiteIsNotACycle()
    {
        var process = new ProcessDefinition
        {
            Id = "intake",
            Steps = [Step("start"), Step("review", ["start"]), Step("approve", ["START"])],
        };
        CreateSut().Validate(Service(processes: [process]));
    }

    [Theory]
    [InlineData("result")]
    [InlineData("input")]
    public void Validate_InvalidStepValues_RejectsInvalidRegistration(string location)
    {
        var invalid = Value("value", new ValueSchema { Type = "string" }) with { Presence = null! };
        var step = location == "result"
            ? Step("start") with { Result = invalid }
            : Step("start") with { Inputs = [invalid] };
        RejectsInvalidRegistration(Service(processes: [new ProcessDefinition { Id = "intake", Steps = [step] }]));
    }

    [Fact]
    public void Validate_NestedObjectPropertyRequiresPresence()
    {
        var schema = new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["child"] = Value("child", new ValueSchema { Type = "string" }) with { Presence = null! },
            },
        };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [Value("root", schema)] }]));
    }

    [Fact]
    public void Validate_AvailabilityLimitsDoNotCreatePrerequisiteCycles()
    {
        var process = new ProcessDefinition
        {
            Id = "intake",
            Steps =
            [
                Step("first") with { Availability = new StepAvailabilityDefinition { AvailableUntil = ["second"] } },
                Step("second") with { Availability = new StepAvailabilityDefinition { AvailableUntil = ["first"] } },
            ],
        };
        CreateSut().Validate(Service(processes: [process]));
    }

    [Theory]
    [InlineData("longText", "string", null)]
    [InlineData("boolean", "boolean", null)]
    [InlineData("wholeNumber", "integer", null)]
    [InlineData("number", "number", null)]
    [InlineData("date", "string", "date")]
    [InlineData("dateTime", "string", "date-time")]
    public void Validate_QueryInputItemTypeMatchesItsTechnicalSchema(string itemType, string type, string? format)
    {
        var input = Value("input", new ValueSchema { Type = type, Format = format }) with { ItemType = itemType };
        CreateSut().Validate(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [input] }]));
    }

    [Theory]
    [InlineData("group", "string")]
    [InlineData("display", "string")]
    [InlineData("dateTime", "boolean")]
    [InlineData("unexpected", "string")]
    [InlineData("choice", "string")]
    public void Validate_RejectsUnsupportedOrMismatchedInputItemType(string itemType, string type)
    {
        var input = Value("input", new ValueSchema { Type = type }) with { ItemType = itemType };
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition { Id = "orders", Fields = [input] }]));
    }

    [Fact]
    public void Validate_ChoiceRequiresALookupAndOutputsCannotDescribeInputTypes()
    {
        var choice = Value("id", new ValueSchema { Type = "string", Format = "uuid" }) with
        {
            ItemType = "choice",
            ValueSource = new ValueSourceDefinition
            {
                Kind = "lookup",
                Lookup = new LookupSourceDefinition
                {
                    Service = new ServiceReference { Name = "member", Version = "1" },
                    Queryable = "Members",
                    ValueField = "id",
                    Group = "member",
                },
            },
        };
        CreateSut().Validate(Service(processes: [new ProcessDefinition { Id = "intake", Steps = [Step("capture") with { Inputs = [choice] }] }]));

        RejectsInvalidRegistration(Service(processes: [new ProcessDefinition
        {
            Id = "intake",
            Steps = [Step("capture") with { Result = choice }],
        }]));
        RejectsInvalidRegistration(Service(queryables: [new QueryableDefinition
        {
            Id = "members",
            Result = Result(new ValueSchema { Type = "object", Properties = new Dictionary<string, ValueDefinition> { ["id"] = choice } }),
        }]));
        var nested = Value("nested", new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["name"] = Value("name", new ValueSchema { Type = "string" }) with { ItemType = "text" },
            },
        });
        RejectsInvalidRegistration(Service(processes: [new ProcessDefinition
        {
            Id = "intake",
            Steps = [Step("capture") with { Inputs = [nested] }],
        }]));
    }

    private static QueryResultDefinition Result(ValueSchema schema) => new() { Kind = "collection", ItemSchema = schema };

    private static void RejectsInvalidRegistration(ServiceDefinition service)
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Validate(service));
        Assert.Equal(RegistryErrorCodes.InvalidRegistration, exception.Code);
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

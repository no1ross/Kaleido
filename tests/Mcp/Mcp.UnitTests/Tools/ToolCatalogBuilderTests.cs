using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Mcp.Tools.UnitTests;

public sealed class ToolCatalogBuilderTests
    : Kaleido.UnitTests.SutFixture
{
    private static ToolCatalogBuilder CreateSut(
        Func<string, string, ToolName>? naming = null,
        McpToolListing listing = McpToolListing.All,
        IReadOnlyList<string>? listedTools = null,
        bool requireConfirmation = false)
    {
        var names = new Mock<IToolNameBuilder>();
        names.Setup(x => x.Build(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string service, string type) => naming?.Invoke(service, type) ?? new ToolName($"{service}_{type}".ToLowerInvariant(), false));

        var schemas = new Mock<IToolSchemaBuilder>();
        schemas.Setup(x => x.ForValue(It.IsAny<ValueDefinition>(), It.IsAny<string?>()))
            .Returns((ValueDefinition value, string? description) =>
            {
                var text = description ?? value.Description;
                if (!string.IsNullOrWhiteSpace(value.Prompt))
                {
                    text = string.Join(' ', new[] { text, value.Prompt.Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)));
                }

                return text is null
                    ? new JsonObject { ["type"] = value.Schema.Type }
                    : new JsonObject { ["type"] = value.Schema.Type, ["description"] = text };
            });
        schemas.Setup(x => x.IsRequired(It.IsAny<ValueDefinition>()))
            .Returns((ValueDefinition value) => value.Presence.Required);

        return new ToolCatalogBuilder(
            names.Object,
            schemas.Object,
            new KaleidoMcpOptions { Instructions = "test", ToolListing = listing, ListedTools = listedTools ?? [], RequireConfirmation = requireConfirmation });
    }

    [Theory]
    [InlineData("integer", "integer", "7")]
    [InlineData("number", "number", "7.5")]
    [InlineData("boolean", "boolean", "true")]
    [InlineData("string", "string", "ready")]
    public void QueryTool_FilterDescriptionsUseExactTypedAllowedValues(string type, string kind, string expected)
    {
        var schema = new ValueSchema
        {
            Type = type,
            AllowedValues = [new AllowedValueDefinition
            {
                Kind = kind,
                NumericValue = type is "integer" ? 7 : type is "number" ? 7.5m : null,
                BooleanValue = type is "boolean" ? true : null,
                StringValue = type is "string" ? "ready" : null,
            }],
        };
        var field = Value("status", schema, "The status.") with
        {
            Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals"] } },
        };
        var catalog = Build(Registry(queryables: [Patients() with { Fields = [field] }]));
        var tool = Tool(catalog, "clinic_patientsource");
        var filters = tool.Definition.InputSchema.GetProperty("properties").GetProperty("filters");

        Assert.Contains($"status ({expected}", filters.GetProperty("description").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_NullableFilterChoiceIsDescribedWithoutInventingAValue()
    {
        var field = Value("status", new ValueSchema
        {
            Type = "number",
            Nullable = true,
            AllowedValues =
            [
                new AllowedValueDefinition { Kind = "number", NumericValue = 7m },
                new AllowedValueDefinition { Kind = "null" },
            ],
        }, "Status.") with
        {
            Presence = new PresenceDefinition { Required = false, Nullable = true },
            Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals", "isNull"] } },
        };
        var catalog = Build(Registry(queryables: [Patients() with { Fields = [field] }]));
        var filter = Tool(catalog, "clinic_patientsource").Definition.InputSchema.GetProperty("properties").GetProperty("filters");

        Assert.Contains("status (7|null, Status): equals, isNull", filter.GetProperty("description").GetString(), StringComparison.Ordinal);
    }

    private static readonly ValueSchema Text = new() { Type = "string" };
    private static readonly StepAvailabilityDefinition Available = new();
    private static readonly StepBehaviorDefinition Operation = new() { Purpose = "operation" };
    private static readonly QueryResultDefinition EmptyResult = Result([]);

    private static ValueDefinition Value(string id, ValueSchema? schema = null, string? description = null, bool required = false) => new()
    {
        Id = id,
        Schema = schema ?? Text,
        Description = description,
        Presence = new PresenceDefinition { Required = required, Nullable = false },
    };

    private static ValueDefinition ResultValue(IEnumerable<ValueDefinition> fields) => Value("result", new ValueSchema
    {
        Type = "object",
        Properties = fields.ToDictionary(x => x.Id, StringComparer.Ordinal),
    });

    private static QueryResultDefinition Result(IEnumerable<ValueDefinition> fields) => new()
    {
        Kind = "collection",
        ItemSchema = new ValueSchema { Type = "object", Properties = fields.ToDictionary(x => x.Id, StringComparer.Ordinal) },
    };

    private static IReadOnlyList<BindingDefinition> QueryBinding(string path) =>
        [new BindingDefinition { Transport = "http", Operation = "query", Http = new HttpBindingDefinition { Method = "POST", Path = path } }];

    private static IReadOnlyList<BindingDefinition> ExecuteBinding(string path) =>
        [new BindingDefinition { Transport = "http", Operation = "execute", Http = new HttpBindingDefinition { Method = "POST", Path = path } }];

    private static QueryableDefinition Patients(string? queryUrl = "/clinic/queryable/patients/query") => new()
    {
        Id = "PatientSource",
        DisplayName = "Patients",
        Description = "Patients registered at the clinic",
        DataSourceDescription = "EHR",
        Bindings = queryUrl is null ? [] : QueryBinding(queryUrl),
        Paging = new PagingDefinition { DefaultPageSize = 25, MaximumPageSize = 100 },
        Fields =
        [
            Value("Id", new ValueSchema { Type = "integer" }, "The id.") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals", "in"] } } },
            Value("Name") with { Capabilities = new FieldCapabilities { Search = new SearchCapability { Priority = 1, Match = "contains" }, Sort = new SortCapability { Directions = ["ascending", "descending"] } } },
        ],
        Parameters = [Value("ClinicId", description: "The clinic.", required: true)],
        Result = Result([Value("Id"), Value("Name")]),
        Views = [new QueryableViewDefinition { Id = "PatientCardViewSource", DisplayName = "Patient card", Description = "A card.", Result = EmptyResult, Bindings = QueryBinding("/clinic/queryable/patients/views/card/query") }],
    };

    private static ProcessDefinition Visits() => new()
    {
        Id = "clinic",
        InitialSteps = ["StartVisitStep"],
        Steps =
        [
            new StepDefinition
            {
                Id = "StartVisitStep", DisplayName = "Start visit", Description = "Opens a visit",
                Availability = Available, Behavior = Operation, Bindings = ExecuteBinding("/clinic/processes/steps/StartVisitStep"),
                Inputs =
                [
                    Value("PatientId", new ValueSchema { Type = "integer" }, "The patient.", required: true) with { DisplayName = "Patient", Prompt = "Ask: Which patient?" },
                    Value("Reason"),
                ],
                Result = ResultValue([Value("VisitId")]),
            },
            new StepDefinition { Id = "VisitQuestionsStep", Availability = Available, Behavior = new StepBehaviorDefinition { Purpose = "information" }, Bindings = ExecuteBinding("/clinic/processes/steps/VisitQuestionsStep") },
            new StepDefinition { Id = "CloseVisitStep", Description = "Closes the visit", Availability = Available, Behavior = Operation, Bindings = ExecuteBinding("/clinic/processes/steps/CloseVisitStep") },
        ],
    };

    private static StepDefinition Step(string id, string? description = null, IReadOnlyList<BindingDefinition>? bindings = null) => new()
    {
        Id = id,
        Description = description,
        Availability = Available,
        Behavior = Operation,
        Bindings = bindings ?? [],
    };

    private static IReadOnlyList<ClassificationDefinition> Classes(params string[] labels) =>
        [.. labels.Select(x => new ClassificationDefinition { Namespace = x.Contains(':', StringComparison.Ordinal) ? x.Split(':')[0] : "Clinic", Code = x.Split(':')[^1] })];

    private static ValueSourceDefinition Lookup(string service, string source, string field, string? view = null, string group = "patient", IReadOnlyList<string>? display = null) => new()
    {
        Kind = "lookup",
        Lookup = new LookupSourceDefinition
        {
            Service = new ServiceReference { Name = service, Version = "1" },
            Queryable = source,
            View = view,
            ValueField = field,
            Group = group,
            DisplayFields = display ?? [],
        },
    };

    private static ServiceDefinition Service(string name, string version = "1", IReadOnlyList<ProcessDefinition>? processes = null, IReadOnlyList<QueryableDefinition>? queryables = null) => new()
    {
        Id = new ServiceReference { Name = name, Version = version },
        Availability = new AvailabilityDefinition { Status = "notReported" },
        Processes = processes ?? [],
        Queryables = queryables ?? [],
    };

    private static RegistryDocument Registry(IReadOnlyList<ProcessDefinition>? processes = null, IReadOnlyList<QueryableDefinition>? queryables = null,
        string revision = "r7", bool partial = false, IReadOnlyList<RegistryError>? errors = null, string queryVersion = "1", string processVersion = "1")
    {
        var services = new List<ServiceDefinition>();
        if (queryables is { Count: > 0 })
        {
            services.Add(Service("clinic", queryVersion, queryables: queryables));
        }

        if (processes is { Count: > 0 })
        {
            services.AddRange(processes.GroupBy(x => x.Id, StringComparer.Ordinal).Select(group =>
                Service(group.Key, processVersion, processes: [.. group])));
        }

        return Document(services, revision, partial, errors);
    }

    private static RegistryDocument Document(IEnumerable<ServiceDefinition> services, string revision = "r7", bool partial = false, IReadOnlyList<RegistryError>? errors = null) => new()
    {
        Contract = new RegistryContractDescriptor { Name = "kaleido-registry", Version = "1.0" },
        Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = revision, Partial = partial },
        Diagnostics = new RegistryDiagnostics { Errors = errors ?? [] },
        Services = services.GroupBy(x => x.Id).Select(group => group.First() with
        {
            Processes = [.. group.SelectMany(x => x.Processes)],
            Queryables = [.. group.SelectMany(x => x.Queryables)],
        }).ToArray(),
    };

    private static ToolCatalog Build(RegistryDocument registry) => CreateSut().Build(registry);

    private static KaleidoTool Tool(ToolCatalog catalog, string name) =>
        catalog.Find(name) ?? throw new Xunit.Sdk.XunitException($"No tool {name}; have {string.Join(", ", catalog.Tools.Select(x => x.Definition.Name))}");

    [Fact]
    public void Build_MakesQueryToolsForSourcesAndViews_StepToolsForOrdinarySteps_AndTheBuiltIns()
    {
        var catalog = Build(Registry(processes: [Visits()], queryables: [Patients()]));

        Assert.Equal(
            ["clinic_patientsource", "clinic_patientcardviewsource", "clinic_closevisitstep", "clinic_startvisitstep", "answer_information_request", "get_process_state"],
            catalog.Tools.Select(x => x.Definition.Name));
        Assert.Equal("r7", catalog.Revision);
        Assert.Equal(["clinic"], catalog.ProcessServices);
    }

    [Fact]
    public void Build_TwoVersionsOfOneCapability_HaveDistinctToolsPinnedToTheirPublishedRoutes()
    {
        static ServiceDefinition VersionedVisits(string version) => Service("clinic", version, processes:
            [Visits() with { Steps = [.. Visits().Steps.Select(x => x with { Bindings = ExecuteBinding($"/clinic/{version}/processes/steps/{x.Id.ToLowerInvariant()}") })] }]);
        var catalog = Build(Document([VersionedVisits("1"), VersionedVisits("2")]));

        var tools = catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step && x.CapabilityName == "StartVisitStep").OrderBy(x => x.ServiceVersion, StringComparer.Ordinal).ToArray();

        Assert.Equal(["1", "2"], tools.Select(x => x.ServiceVersion));
        Assert.Equal(2, tools.Select(x => x.Definition.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["/clinic/1/processes/steps/startvisitstep", "/clinic/2/processes/steps/startvisitstep"],
            tools.Select(x => catalog.FindStepMetadata(x.Service, x.CapabilityName, x.ServiceVersion)?.Bindings.Single().Http?.Path));
        Assert.Equal(["clinic"], catalog.ProcessServices);
    }

    [Fact]
    public void AnswerInformationRequest_AcceptsTheVersionPublishedWithThePendingQuestions()
    {
        var catalog = Build(Registry(processes: [Visits()]));
        var properties = Tool(catalog, ToolCatalogBuilder.AnswerInformationRequestTool).Definition.InputSchema.GetProperty("properties");

        Assert.Equal("string", properties.GetProperty("serviceVersion").GetProperty("type").GetString());
    }

    [Fact]
    public void GetProcessState_AllowsAnExplicitServiceVersionForOlderProcesses()
    {
        var catalog = Build(Registry(processes: [Visits()]));
        var properties = Tool(catalog, ToolCatalogBuilder.GetProcessStateTool).Definition.InputSchema.GetProperty("properties");

        Assert.Equal("string", properties.GetProperty("serviceVersion").GetProperty("type").GetString());
    }

    [Fact]
    public void Build_InformationSteps_AreNeverTools()
    {
        var catalog = Build(Registry(processes: [Visits()]));

        Assert.Null(catalog.Find("clinic_visitquestionsstep"));
        Assert.Null(catalog.FindStep("clinic", "VisitQuestionsStep"));
        Assert.True(catalog.FindStepMetadata("clinic", "VisitQuestionsStep", serviceVersion: null)?.Behavior.Purpose == "information");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Build_WithoutExactlyOnePublishedQueryOperation_DoesNotOfferAnUncallableSource(int operations)
    {
        var query = QueryBinding("/clinic/1/queryable/patients/query").Single();
        var source = Patients() with { Bindings = Enumerable.Repeat(query, operations).ToArray(), Views = [] };

        Assert.Null(Build(Registry(queryables: [source])).Find("clinic_patientsource"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Build_WithoutExactlyOnePublishedExecuteOperation_DoesNotOfferAnUncallableStep(int operations)
    {
        var execute = ExecuteBinding("/clinic/1/processes/steps/startvisitstep").Single();
        var step = Visits().Steps.First(x => x.Id == "StartVisitStep");
        var processor = Visits() with { Steps = [step with { Bindings = Enumerable.Repeat(execute, operations).ToArray() }] };

        Assert.Null(Build(Registry(processes: [processor])).Find("clinic_startvisitstep"));
    }

    [Theory]
    [InlineData("http", "query", null)]
    [InlineData("grpc", "query", "POST")]
    [InlineData("http", "execute", "POST")]
    [InlineData("http", "query", "GET")]
    public void Build_SourceWithoutAPostQueryHttpBinding_IsNotCallable(string transport, string operation, string? method)
    {
        var source = Patients() with
        {
            Bindings = [new BindingDefinition
            {
                Transport = transport,
                Operation = operation,
                Http = method is null ? null : new HttpBindingDefinition { Method = method, Path = "/clinic/queryable/patients/query" },
            }],
            Views = [],
        };

        Assert.Null(Build(Registry(queryables: [source])).Find("clinic_patientsource"));
    }

    [Fact]
    public void Build_WithoutProcesses_HasNoBuiltInTools()
    {
        var catalog = Build(Registry(queryables: [Patients()]));

        Assert.Null(catalog.Find(ToolCatalogBuilder.AnswerInformationRequestTool));
        Assert.Null(catalog.Find(ToolCatalogBuilder.GetProcessStateTool));
    }

    [Fact]
    public void Build_ASourceWithoutAPublishedQueryBinding_HasOnlyItsViews()
    {
        var catalog = Build(Registry(queryables: [Patients(queryUrl: null)]));

        Assert.Null(catalog.Find("clinic_patientsource"));
        Assert.NotNull(catalog.Find("clinic_patientcardviewsource"));
    }

    [Fact]
    public void QueryTool_IsReadOnly_Described_AndNamesThePublishedSource()
    {
        var tool = Tool(Build(Registry(queryables: [Patients()])), "clinic_patientsource");

        Assert.Equal(KaleidoToolKind.Query, tool.Kind);
        Assert.Equal(("clinic", "PatientSource"), (tool.Service, tool.CapabilityName));
        Assert.True(tool.Definition.Annotations?.ReadOnlyHint);
        Assert.True(tool.Definition.Annotations?.IdempotentHint);
        Assert.StartsWith("Patients: Patients registered at the clinic.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("Data source: EHR.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("Returns: Id, Name.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.EndsWith("Read-only.", tool.Definition.Description, StringComparison.Ordinal);
    }

    // What the result fields mean, for the agent reading the data (#213); undescribed fields are left out.
    [Fact]
    public void Tools_KeepTheDescribedOutputFields_ByNameIgnoringCase()
    {
        var patients = Patients() with
        {
            Result = Result([Value("Id", description: " The patient's id. "), Value("Name")]),
            Views = [Patients().Views[0] with { Result = Result([Value("Card", description: "The printed card.")]) }],
        };
        var visits = Visits() with
        {
            Steps = [Visits().Steps[0] with { Result = ResultValue([Value("VisitId", description: "The visit opened.")]) }],
        };

        var catalog = Build(Registry(processes: [visits], queryables: [patients]));

        var source = Tool(catalog, "clinic_patientsource").OutputDescriptions;
        Assert.Equal("The patient's id.", source["id"]);
        Assert.False(source.ContainsKey("Name"));
        Assert.Equal("The printed card.", Tool(catalog, "clinic_patientcardviewsource").OutputDescriptions["card"]);
        Assert.Equal("The visit opened.", Tool(catalog, "clinic_startvisitstep").OutputDescriptions["visitId"]);
    }

    [Fact]
    public void QueryTool_SchemaOffersOnlyWhatTheSourceSupports()
    {
        var properties = Tool(Build(Registry(queryables: [Patients()])), "clinic_patientsource")
            .Definition.InputSchema.GetProperty("properties");

        Assert.Contains("Name (contains)", properties.GetProperty("searchText").GetProperty("description").GetString(), StringComparison.Ordinal);

        var filters = properties.GetProperty("filters");
        Assert.Contains("Id (integer, The id): equals, in", filters.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Equal(["Id"], filters.GetProperty("items").GetProperty("properties").GetProperty("field").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));

        Assert.Equal(["Name"], properties.GetProperty("sort").GetProperty("items").GetProperty("properties").GetProperty("field").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(100, properties.GetProperty("page").GetProperty("properties").GetProperty("size").GetProperty("maximum").GetInt32());
        Assert.Equal(["clinicId"], properties.GetProperty("parameters").GetProperty("required").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void QueryTool_FilterAndSortSchemasRestrictEachFieldToItsOwnOperatorsAndDirections()
    {
        var patients = Patients() with
        {
            Fields =
            [
                Value("Id", new ValueSchema { Type = "integer" }, "The id.") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals", "in"] }, Sort = new SortCapability { Directions = ["ascending"] } } },
                Value("Name", description: "The name.") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["contains"] }, Sort = new SortCapability { Directions = ["descending"] } } },
            ],
        };
        var properties = Tool(Build(Registry(queryables: [patients])), "clinic_patientsource").Definition.InputSchema.GetProperty("properties");
        var filters = properties.GetProperty("filters").GetProperty("items").GetProperty("oneOf").EnumerateArray().ToArray();
        var sort = properties.GetProperty("sort").GetProperty("items").GetProperty("oneOf").EnumerateArray().ToArray();

        Assert.Equal(["Id", "Name"], filters.Select(x => x.GetProperty("properties").GetProperty("field").GetProperty("const").GetString()));
        Assert.Equal(["equals", "in"], filters[0].GetProperty("properties").GetProperty("operator").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["contains"], filters[1].GetProperty("properties").GetProperty("operator").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["ascending"], sort[0].GetProperty("properties").GetProperty("direction").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["descending"], sort[1].GetProperty("properties").GetProperty("direction").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.False(properties.TryGetProperty("searchText", out _));
    }

    [Fact]
    public void QueryTool_WithARequiredParameter_RequiresParameters()
    {
        var schema = Tool(Build(Registry(queryables: [Patients()])), "clinic_patientsource").Definition.InputSchema;

        Assert.Equal(["parameters"], schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void QueryTool_WithoutProcesses_HasNoProcessId()
    {
        var tool = Tool(Build(Registry(queryables: [Patients()])), "clinic_patientsource");

        Assert.False(tool.Definition.InputSchema.GetProperty("properties").TryGetProperty("processId", out _));
        Assert.DoesNotContain("processId", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_WhereProcessesExist_TakesAnOptionalTopLevelProcessId()
    {
        var tool = Tool(Build(Registry(processes: [Visits()], queryables: [Patients()])), "clinic_patientsource");
        var schema = tool.Definition.InputSchema;

        Assert.Equal("uuid", schema.GetProperty("properties").GetProperty("processId").GetProperty("format").GetString());
        Assert.Equal(["parameters"], schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.False(tool.ParametersTakeProcessId);
        Assert.Contains("Pass the processId of the process you are working on, when there is one.", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_WhoseSourceDeclaresAProcessId_TakesItOnlyAtTheTopLevel()
    {
        var scoped = Patients() with
        {
            Parameters = [Value("ProcessId", description: "The visit this search is for.", required: true)]
        };

        var tool = Tool(Build(Registry(processes: [Visits()], queryables: [scoped])), "clinic_patientsource");
        var schema = tool.Definition.InputSchema;
        var properties = schema.GetProperty("properties");

        Assert.True(tool.ParametersTakeProcessId);
        Assert.False(properties.TryGetProperty("parameters", out _));
        Assert.StartsWith("The visit this search is for.", properties.GetProperty("processId").GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Equal(["processId"], schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("Scoped to one process: pass its processId.", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewTool_UsesItsSourcesFields_AndNamesItsSource()
    {
        var tool = Tool(Build(Registry(queryables: [Patients()])), "clinic_patientcardviewsource");

        Assert.Equal(("clinic", "PatientSource", "PatientCardViewSource"), (tool.Service, tool.SourceName, tool.ViewName));
        Assert.Contains("A view of Patients.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.True(tool.Definition.InputSchema.GetProperty("properties").TryGetProperty("searchText", out _));
    }

    [Fact]
    public void ViewTool_UsesItsOwnPagingParametersAndResult_NotTheSourcesDirectQueryShape()
    {
        var patients = Patients() with
        {
            Parameters = [Value("ClinicId", required: true)],
            Result = Result([Value("SourceId", description: "The source id.")]),
            Views = [Patients().Views[0] with
            {
                Parameters = [Value("CardId", description: "The card id.", required: true)],
                Paging = new PagingDefinition { DefaultPageSize = 5, MaximumPageSize = 10 },
                Result = Result([Value("CardId", description: "The card returned.")]),
            }],
        };
        var catalog = Build(Registry(queryables: [patients]));
        var source = Tool(catalog, "clinic_patientsource");
        var view = Tool(catalog, "clinic_patientcardviewsource");
        var properties = view.Definition.InputSchema.GetProperty("properties");

        Assert.Equal(["cardId"], properties.GetProperty("parameters").GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.False(properties.GetProperty("parameters").GetProperty("properties").TryGetProperty("clinicId", out _));
        Assert.Equal(10, properties.GetProperty("page").GetProperty("properties").GetProperty("size").GetProperty("maximum").GetInt32());
        Assert.Contains("Default size 5", properties.GetProperty("page").GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Contains("Returns: CardId.", view.Definition.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("SourceId", view.Definition.Description, StringComparison.Ordinal);
        Assert.Equal("The card returned.", view.OutputDescriptions["cardId"]);
        Assert.Equal("The source id.", source.OutputDescriptions["sourceId"]);
        Assert.Equal(100, source.Definition.InputSchema.GetProperty("properties").GetProperty("page").GetProperty("properties").GetProperty("size").GetProperty("maximum").GetInt32());
    }

    [Fact]
    public void QueryTool_WithoutADescribedDirectResult_DoesNotInventReturnedFields()
    {
        var patients = Patients() with { Result = null };
        var catalog = Build(Registry(queryables: [patients]));
        var source = Tool(catalog, "clinic_patientsource");

        Assert.DoesNotContain("Returns:", source.Definition.Description, StringComparison.Ordinal);
        Assert.Empty(source.OutputDescriptions);
        Assert.Contains("clinic_patientcardviewsource", catalog.Tools.Select(x => x.Definition.Name));
    }

    [Fact]
    public void Tools_WithScalarResults_DoNotInventNamedOutputFields()
    {
        var scalar = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } };
        var patients = Patients() with
        {
            Result = scalar,
            Views = [Patients().Views[0] with { Result = scalar }],
        };
        var visits = Visits() with
        {
            Steps = [Visits().Steps[0] with { Result = Value("Message", new ValueSchema { Type = "string" }) }],
        };
        var catalog = Build(Registry(processes: [visits], queryables: [patients]));

        foreach (var name in new[] { "clinic_patientsource", "clinic_patientcardviewsource", "clinic_startvisitstep" })
        {
            var tool = Tool(catalog, name);
            Assert.Empty(tool.OutputDescriptions);
            Assert.DoesNotContain("Returns:", tool.Definition.Description, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StepTool_ChangesState_TakesAProcessId_AndTheStepsFields()
    {
        var tool = Tool(Build(Registry(processes: [Visits()])), "clinic_startvisitstep");
        var schema = tool.Definition.InputSchema;
        var properties = schema.GetProperty("properties");

        Assert.Equal(KaleidoToolKind.Step, tool.Kind);
        Assert.True(tool.IsInitial);
        Assert.False(tool.Definition.Annotations?.ReadOnlyHint);
        Assert.Equal("uuid", properties.GetProperty("processId").GetProperty("format").GetString());
        Assert.Equal("The patient. Label: Patient. Ask: Which patient?", properties.GetProperty("patientId").GetProperty("description").GetString());
        Assert.Equal(["patientId"], schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("Can start a new process", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("Returns: VisitId.", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void StepTool_ByDefault_IsNeitherDestructiveNorOpenWorld_AndAnInitialStepIsNotIdempotent()
    {
        var tool = Tool(Build(Registry(processes: [Visits()])), "clinic_startvisitstep");

        Assert.False(tool.Definition.Annotations?.DestructiveHint);
        Assert.False(tool.Definition.Annotations?.OpenWorldHint);

        // #440: an initial step called again without a processId starts another process.
        Assert.False(tool.Definition.Annotations?.IdempotentHint);
        Assert.False(tool.Repeatable);
        Assert.DoesNotContain("Cannot be undone.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("confirm", tool.Definition.Description, StringComparison.Ordinal);
    }

    // #440: a non-repeatable step continuing a process is not run again once completed: calling it
    // again has no additional effect.
    [Fact]
    public void StepTool_ANonRepeatableStepContinuingAProcess_IsIdempotent()
    {
        var tool = Tool(Build(Registry(processes: [Visits()])), "clinic_closevisitstep");

        Assert.True(tool.Definition.Annotations?.IdempotentHint);
    }

    [Fact]
    public void StepTool_TheDeclaredBehavior_MapsToTheAnnotationsAndTheDescription()
    {
        var processor = new ProcessDefinition
        {
            Id = "billing",
            InitialSteps = ["ChargeCardStep"],
            Steps = [Step("ChargeCardStep", "Charges the card", ExecuteBinding("/billing/processes/steps/ChargeCardStep")) with
            {
                Behavior = Operation with { Repeatable = true, Destructive = true, External = true, RequiresConfirmation = true },
            }],
        };

        var tool = Tool(Build(Document([Service("billing", processes: [processor])])), "billing_chargecardstep");

        Assert.True(tool.Definition.Annotations?.DestructiveHint);
        Assert.True(tool.Definition.Annotations?.OpenWorldHint);
        Assert.False(tool.Definition.Annotations?.IdempotentHint);
        Assert.True(tool.Repeatable);
        Assert.Contains("Cannot be undone.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("Reaches outside systems.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("Ask the user to confirm before calling.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.True(tool.RequiresConfirmation);
    }

    // #439: with the confirmation round on, the description says what happens instead of asking the agent.
    [Fact]
    public void Tools_WithRequireConfirmation_SayTheUserConfirmsInAForm()
    {
        var processor = new ProcessDefinition
        {
            Id = "billing",
            InitialSteps = ["ChargeCardStep"],
            Steps = [Step("ChargeCardStep", bindings: ExecuteBinding("/billing/processes/steps/ChargeCardStep")) with { Behavior = Operation with { RequiresConfirmation = true } }],
        };

        var tool = Tool(CreateSut(requireConfirmation: true).Build(Document([Service("billing", processes: [processor])])), "billing_chargecardstep");

        Assert.Contains("The user is asked to confirm in a form before it runs", tool.Definition.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("Ask the user to confirm", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_MarkClassifiedInputsParametersAndReturnedFieldsAsSensitive()
    {
        var phi = Classes("Clinic:PHI");
        var visits = Visits() with
        {
            Steps = [Visits().Steps[0] with { Inputs = [Value("PatientName", description: "The patient's name.") with { Classifications = phi }] }],
        };
        var patients = Patients() with
        {
            Parameters = [Value("Ssn") with { Classifications = phi }],
            Result = Result([Value("Id"), Value("Name") with { Classifications = phi }]),
        };
        var catalog = Build(Registry(processes: [visits], queryables: [patients]));

        var step = Tool(catalog, "clinic_startvisitstep").Definition;
        var query = Tool(catalog, "clinic_patientsource").Definition;

        Assert.Equal("The patient's name. Sensitive (PHI).", step.InputSchema.GetProperty("properties").GetProperty("patientName").GetProperty("description").GetString());
        Assert.Equal("Sensitive (PHI).", query.InputSchema.GetProperty("properties").GetProperty("parameters").GetProperty("properties").GetProperty("ssn").GetProperty("description").GetString());
        Assert.Contains("Returns: Id, Name (PHI).", query.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void StepTool_ThatIsNotInitial_RequiresTheProcessId()
    {
        var tool = Tool(Build(Registry(processes: [Visits()])), "clinic_closevisitstep");

        Assert.Equal(["processId"], tool.Definition.InputSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("pass its processId", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void StepTool_UsesInitialIdsNotDependenciesOrAccessToDecideWhichStepsCanStart()
    {
        var access = new AccessDefinition { Mode = "restricted", Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = ["clinician"] }] };
        var visits = Visits() with
        {
            Steps =
            [
                Visits().Steps[0] with { Access = access },
                Visits().Steps[2] with { Access = access, Availability = Available with { DependsOn = ["StartVisitStep"], AvailableAfter = ["StartVisitStep"] } },
                Visits().Steps[1],
            ],
        };
        var catalog = Build(Registry(processes: [visits]));
        var initial = Tool(catalog, "clinic_startvisitstep");
        var dependent = Tool(catalog, "clinic_closevisitstep");

        Assert.True(initial.IsInitial);
        Assert.False(dependent.IsInitial);
        Assert.Equal(["processId"], dependent.Definition.InputSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(["StartVisitStep"], catalog.FindStepMetadata("clinic", "CloseVisitStep", "1")?.Availability.DependsOn);
        Assert.Equal("restricted", catalog.FindStepMetadata("clinic", "CloseVisitStep", "1")?.Access?.Mode);
        Assert.Equal("restricted", catalog.FindStepMetadata("clinic", "StartVisitStep", "1")?.Access?.Mode);
        Assert.Null(catalog.FindStep("clinic", "VisitQuestionsStep", "1"));
        Assert.Equal("information", catalog.FindStepMetadata("clinic", "VisitQuestionsStep", "1")?.Behavior.Purpose);
    }

    [Fact]
    public void BuiltInTools_OfferTheServicesThatHaveProcesses()
    {
        var catalog = Build(Registry(processes: [Visits()]));

        foreach (var name in new[] { ToolCatalogBuilder.AnswerInformationRequestTool, ToolCatalogBuilder.GetProcessStateTool })
        {
            var service = Tool(catalog, name).Definition.InputSchema.GetProperty("properties").GetProperty("service");

            Assert.Equal(["clinic"], service.GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        }

        Assert.Contains("Never answer on the user's behalf", Tool(catalog, ToolCatalogBuilder.AnswerInformationRequestTool).Definition.Description, StringComparison.Ordinal);
        Assert.Contains("counts only after the user confirms it", Tool(catalog, ToolCatalogBuilder.AnswerInformationRequestTool).Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_CollectsWhatHasNoDescription()
    {
        var catalog = Build(Registry(processes: [Visits()], queryables: [Patients()]));

        Assert.Contains("clinic.PatientSource.Name", catalog.MissingDescriptions);
        Assert.Contains("clinic_startvisitstep.reason", catalog.MissingDescriptions);
        Assert.DoesNotContain("clinic_startvisitstep.patientId", catalog.MissingDescriptions);
    }

    // The source and its view share the query context's fields: a missing field description is
    // reported once for the field, not once per tool.
    [Fact]
    public void Build_ReportsAMissingFieldDescriptionOnce()
    {
        var catalog = Build(Registry(queryables: [Patients()]));

        Assert.Single(catalog.MissingDescriptions, x => x.EndsWith(".Name", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_ExplainsSearchOnlyAndSortOnlyFields()
    {
        var patients = Patients() with
        {
            Fields =
            [
                Value("Id", new ValueSchema { Type = "integer" }, "The id.") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals"] }, Search = new SearchCapability { Priority = 2, Match = "exact" } } },
                Value("Name", description: "The patient's full name.") with { Capabilities = new FieldCapabilities { Search = new SearchCapability { Priority = 1, Match = "contains" } } },
                Value("Born", description: "The date of birth.") with { Capabilities = new FieldCapabilities { Sort = new SortCapability { Directions = ["ascending"] } } },
            ],
        };

        var schema = Tool(Build(Registry(queryables: [patients])), "clinic_patientsource").Definition.InputSchema.GetProperty("properties");
        var search = schema.GetProperty("searchText").GetProperty("description").GetString();
        var sort = schema.GetProperty("sort").GetProperty("description").GetString();

        Assert.Contains("Name (contains, The patient's full name)", search, StringComparison.Ordinal);
        Assert.Contains("Id (exact)", search, StringComparison.Ordinal);
        Assert.Contains("Born (The date of birth)", sort, StringComparison.Ordinal);
    }

    // A colliding name: the shared base plus the hash of the capability's own identity (#435).
    private static string Hashed(string baseName, string identity)
    {
        var tail = "_" + ToolNameBuilder.Hash(identity);

        return (baseName.Length + tail.Length > ToolNameBuilder.MaxLength ? baseName[..(ToolNameBuilder.MaxLength - tail.Length)] : baseName) + tail;
    }

    [Fact]
    public void Build_KeepsToolNamesUnique_AndRecordsTruncation()
    {
        var sut = CreateSut((service, type) => new ToolName("same", type == "CloseVisitStep"));

        var catalog = sut.Build(Registry(processes: [Visits()]));
        var names = catalog.Tools.Select(x => x.Definition.Name).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("same", names);
        Assert.Contains(Hashed("same", "clinic|1|step|StartVisitStep"), names);
        Assert.Contains(Hashed("same", "clinic|1|step|CloseVisitStep"), names);
        Assert.Contains(catalog.TruncatedNames, x => x.Contains("CloseVisitStep", StringComparison.Ordinal));
        Assert.Equal(2, catalog.NameCollisions.Count);
    }

    // #435: neither side of a collision keeps the plain name, so it can never move from one to the other.
    [Fact]
    public void Build_ASourceAndItsViewWithTheSameName_BothCarryTheirIdentityHash()
    {
        var sut = CreateSut((service, type) => new ToolName("clinic_patient", false));

        var catalog = sut.Build(Registry(queryables: [Patients()]));

        var source = Hashed("clinic_patient", "clinic|1|source|PatientSource");
        var view = Hashed("clinic_patient", "clinic|1|view|PatientSource|PatientCardViewSource");
        Assert.Equal([source, view], catalog.Tools.Select(x => x.Definition.Name));
        Assert.Contains(catalog.NameCollisions, x => x.Contains($"PatientCardViewSource -> {view}", StringComparison.Ordinal));
    }

    // #435: the regression - a caller who sees only one side of a collision gets the same name as a
    // caller who sees both, never the plain name (which another caller's catalog never gives anyone).
    [Fact]
    public void Build_TheNameDependsOnTheUnfilteredRegistry_NotOnWhatTheCallerSees()
    {
        var sut = CreateSut((service, type) => new ToolName("clinic_patient", false));
        var everything = Registry(queryables: [Patients()]);
        var viewOnly = Registry(queryables: [Patients(queryUrl: null)]);

        var full = sut.Build(everything, everything);
        var limited = sut.Build(viewOnly, everything);

        var view = Hashed("clinic_patient", "clinic|1|view|PatientSource|PatientCardViewSource");
        Assert.Equal(view, Assert.Single(limited.Tools).Definition.Name);
        Assert.Contains(full.Tools, x => x.Definition.Name == view);
        Assert.DoesNotContain(full.Tools.Concat(limited.Tools), x => x.Definition.Name == "clinic_patient");
    }

    [Fact]
    public void Build_AVisibleSourceCollidingWithAHiddenView_KeepsTheFullScopesNameWithoutExposingTheView()
    {
        var sut = CreateSut((_, _) => new ToolName("clinic_patient", false));
        var everything = Registry(queryables: [Patients()]);
        var sourceOnly = Registry(queryables: [Patients() with { Views = [] }]);

        var full = sut.Build(everything, everything);
        var limited = sut.Build(sourceOnly, everything);
        var name = Hashed("clinic_patient", "clinic|1|source|PatientSource");

        Assert.Equal(name, Assert.Single(limited.Tools).Definition.Name);
        Assert.Equal(name, Tool(full, name).Definition.Name);
        Assert.Null(limited.Find(Hashed("clinic_patient", "clinic|1|view|PatientSource|PatientCardViewSource")));
        Assert.Equal(["clinic/PatientSource -> " + name + " (derives clinic_patient, shared with another capability)"], limited.NameCollisions);
        Assert.False(limited.IsPartial);
    }

    [Fact]
    public void Build_AUniqueName_StaysPlain_WhateverElseTheRegistryHolds()
    {
        var sut = CreateSut();
        var registry = Registry(processes: [Visits()], queryables: [Patients()]);

        var catalog = sut.Build(Registry(processes: [Visits()]), registry);

        Assert.Contains(catalog.Tools, x => x.Definition.Name == "clinic_startvisitstep");
        Assert.Empty(catalog.NameCollisions);
    }

    [Fact]
    public void Build_ACapabilityDerivingABuiltInToolName_CarriesItsIdentityHash()
    {
        var sut = CreateSut((service, type) => new ToolName(type == "CloseVisitStep" ? ToolCatalogBuilder.GetProcessStateTool : $"{service}_{type}".ToLowerInvariant(), false));

        var catalog = sut.Build(Registry(processes: [Visits()]));

        Assert.Equal(KaleidoToolKind.GetProcessState, Assert.Single(catalog.Tools, x => x.Definition.Name == ToolCatalogBuilder.GetProcessStateTool).Kind);
        Assert.Contains(catalog.Tools, x => x.Definition.Name == Hashed(ToolCatalogBuilder.GetProcessStateTool, "clinic|1|step|CloseVisitStep"));
    }

    // A capability missing from the unfiltered registry (the snapshot changed between the two reads) is
    // named by the same rule within the catalog: plain when unique, hashed when its base is taken or a
    // built-in tool's, and lengthened when even its hashed name is already used.
    [Fact]
    public void Build_ACapabilityMissingFromTheNameScope_IsNamedByTheSameRule_WithinTheCatalog()
    {
        var taken = Hashed("x", "clinic|1|step|CStep");
        var sut = CreateSut((_, type) => new ToolName(
            type switch
            {
                "AStep" => taken,
                "DStep" => ToolCatalogBuilder.GetProcessStateTool,
                "EStep" => "clinic_e",
                _ => "x",
            },
            false));
        var processor = Visits() with
        {
            Steps =
            [
                Step("AStep", "A.", ExecuteBinding("/a")),
                Step("BStep", "B.", ExecuteBinding("/b")),
                Step("CStep", "C.", ExecuteBinding("/c")),
                Step("DStep", "D.", ExecuteBinding("/d")),
                Step("EStep", "E.", ExecuteBinding("/e"))
            ]
        };
        var scope = Registry(processes: [processor with { Steps = processor.Steps.Take(2).ToArray() }]);

        var catalog = sut.Build(Registry(processes: [processor]), scope);

        var names = catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step).Select(x => x.Definition.Name).ToArray();
        Assert.Equal(
            [
                taken,
                "x",
                Hashed("x", "clinic|1|step|CStep#1"),
                Hashed(ToolCatalogBuilder.GetProcessStateTool, "clinic|1|step|DStep"),
                "clinic_e"
            ],
            names);
        Assert.Equal(catalog.Tools.Count, catalog.Tools.Select(x => x.Definition.Name).Distinct(StringComparer.Ordinal).Count());
    }

    // A derived name that repeats one already given (a capability whose plain name equals another's
    // hashed name) gets a longer, still stable derivation.
    [Fact]
    public void Build_AHashedNameThatIsAlsoAPlainName_IsLengthened_StablyAndUniquely()
    {
        var hashedP = Hashed("y", "clinic|1|step|PStep");
        var sut = CreateSut((_, type) => new ToolName(type == "RStep" ? hashedP : "y", false));
        var processor = Visits() with
        {
            Steps =
            [
                Step("PStep", "P.", ExecuteBinding("/p")),
                Step("QStep", "Q.", ExecuteBinding("/q")),
                Step("RStep", "R.", ExecuteBinding("/r"))
            ]
        };

        var catalog = sut.Build(Registry(processes: [processor]));

        Assert.Equal(
            [hashedP, Hashed("y", "clinic|1|step|QStep"), Hashed(hashedP, "clinic|1|step|RStep#1")],
            catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step).Select(x => x.Definition.Name));
    }

    // An information step is never a tool, so it never makes a step's name collide.
    [Fact]
    public void Build_AnInformationStep_DoesNotCountAsACollision()
    {
        var sut = CreateSut((service, type) => new ToolName(type is "StartVisitStep" or "VisitQuestionsStep" ? "clinic_start" : $"{service}_{type}".ToLowerInvariant(), false));

        var catalog = sut.Build(Registry(processes: [Visits()]));

        Assert.Contains(catalog.Tools, x => x.Definition.Name == "clinic_start");
        Assert.Empty(catalog.NameCollisions);
    }

    [Fact]
    public void Build_APartialRegistry_IsMarked_WithTheServicesThatFailed()
    {
        var catalog = Build(Registry(partial: true, errors: [new RegistryError { Source = "radiology", Code = "timeout" }]));

        Assert.True(catalog.IsPartial);
        Assert.Equal(["radiology"], catalog.UnavailableServices);
    }

    [Fact]
    public void Build_ARestrictedCallerSeesOnlyItsPublishedServicesAndSteps_NotTheNameScopesCapabilities()
    {
        var full = Document([Service("clinic", processes: [Visits()], queryables: [Patients()]), Service("referrals", processes: [Referrals()])]);
        var caller = Document([Service("clinic", processes: [Visits() with { InitialSteps = [], Steps = [Visits().Steps[2]] }])], revision: "caller-r8");

        var catalog = CreateSut().Build(caller, full);

        Assert.Equal(["clinic_closevisitstep", "answer_information_request", "get_process_state"], catalog.Tools.Select(x => x.Definition.Name));
        Assert.Equal(["clinic"], catalog.ProcessServices);
        Assert.Equal(["clinic"], Tool(catalog, ToolCatalogBuilder.GetProcessStateTool).Definition.InputSchema.GetProperty("properties").GetProperty("service").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("caller-r8", catalog.Revision);
        Assert.False(catalog.IsPartial);
        Assert.Empty(catalog.UnavailableServices);
        Assert.Single(catalog.Services);
        Assert.Null(catalog.FindStep("clinic", "StartVisitStep"));
        Assert.Null(catalog.FindStepMetadata("clinic", "VisitQuestionsStep", "1"));
    }

    [Fact]
    public void Build_MissingServicesAndReadErrors_MarkTheCatalogPartialWithoutInventingTools()
    {
        var registry = Registry(queryables: [Patients()]) with
        {
            Diagnostics = new RegistryDiagnostics
            {
                Errors = [new RegistryError { Source = "radiology", Code = "timeout" }],
                MissingServices = [new MissingServiceDefinition { Service = new MissingServiceReference { Name = "billing", Version = "1" }, Reason = "lookup" }],
            },
        };

        var catalog = Build(registry);

        Assert.True(catalog.IsPartial);
        Assert.Equal(["radiology", "billing"], catalog.UnavailableServices);
        Assert.DoesNotContain(catalog.Tools, x => x.Service is "radiology" or "billing");
        Assert.Null(catalog.Find(ToolCatalogBuilder.GetProcessStateTool));
    }

    [Fact]
    public void FindStep_MapsANameAndPinnedVersionBackToItsCallerVisibleTool()
    {
        var catalog = Build(Registry(processes: [Visits()]));

        Assert.Equal("clinic_closevisitstep", catalog.FindStep("clinic", "CloseVisitStep", "1")?.Definition.Name);
        Assert.Null(catalog.FindStep("clinic", "CloseVisitStep", "2"));
        Assert.Equal("CloseVisitStep", catalog.FindStepMetadata("clinic", "closevisitstep", "1")?.Id);
    }

    // ── Lookups ──────────────────────────────────────────────────────────────

    private static ProcessDefinition Referrals(string viewName = "PatientCardViewSource") => new()
    {
        Id = "referrals",
        InitialSteps = ["ReferPatientStep"],
        Steps = [Step("ReferPatientStep", "Refers a patient", ExecuteBinding("/referrals/processes/steps/ReferPatientStep")) with
        {
            Inputs =
            [
                Value("PatientId", description: "The patient.") with { ValueSource = Lookup("clinic", "PatientSource", "Id", viewName, display: ["Name", "DateOfBirth"]) },
                Value("PatientName", description: "The patient's name.") with { ValueSource = Lookup("clinic", "PatientSource", "Name", viewName) },
                Value("Reason", description: "Why."),
            ],
        }],
    };

    // ── Front door ───────────────────────────────────────────────────────────

    private static ToolCatalog FrontDoor(params string[] listedTools) =>
        CreateSut(listing: McpToolListing.FrontDoor, listedTools: listedTools)
            .Build(Registry(processes: [Visits(), Referrals()], queryables: [Patients()]));

    private static string[] Listed(ToolCatalog catalog) =>
        [.. catalog.Tools.Where(x => x.Listed).Select(x => x.Definition.Name)];

    [Fact]
    public void All_ListsEveryTool_WithoutTheFrontDoorBuiltIns()
    {
        var catalog = Build(Registry(processes: [Visits()], queryables: [Patients()]));

        Assert.All(catalog.Tools, x => Assert.True(x.Listed));
        Assert.False(catalog.IsFrontDoor);
        Assert.Null(catalog.Find(ToolCatalogBuilder.CallToolTool));
    }

    [Fact]
    public void FrontDoor_ListsTheStartingSteps_TheirLookupQueries_AndTheBuiltIns()
    {
        var catalog = FrontDoor();

        Assert.True(catalog.IsFrontDoor);
        Assert.Equal(
            [
                "clinic_patientcardviewsource",
                "clinic_startvisitstep",
                "referrals_referpatientstep",
                "answer_information_request",
                "get_process_state",
                "search_tools",
                "describe_tool",
                "call_tool",
            ],
            Listed(catalog));
    }

    [Fact]
    public void FrontDoor_KeepsEveryOtherTool_UnlistedButCallable()
    {
        var catalog = FrontDoor();

        Assert.False(Tool(catalog, "clinic_closevisitstep").Listed);
        Assert.False(Tool(catalog, "clinic_patientsource").Listed);
    }

    [Fact]
    public void FrontDoor_ListsTheConfiguredExtras_AndReportsUnknownNames()
    {
        var catalog = FrontDoor("clinic_patientsource", "clinic_nothing");

        Assert.True(Tool(catalog, "clinic_patientsource").Listed);
        Assert.Equal(["clinic_nothing"], catalog.UnknownListedTools);
    }

    [Fact]
    public void FrontDoor_CallTool_KeepsClientsAskingBeforeEachCall()
    {
        var annotations = Tool(FrontDoor(), ToolCatalogBuilder.CallToolTool).Definition.Annotations;

        Assert.False(annotations?.ReadOnlyHint);
        Assert.True(annotations?.DestructiveHint);
    }

    private static string ArgumentDescription(KaleidoTool tool, string argument) =>
        tool.Definition.InputSchema.GetProperty("properties").GetProperty(argument).GetProperty("description").GetString() ?? string.Empty;

    [Fact]
    public void StepTool_ALookup_NamesTheQueryTool_TheResultField_AndTheInputsFromTheSameResult()
    {
        var tool = Tool(Build(Registry(processes: [Referrals()], queryables: [Patients()])), "referrals_referpatientstep");

        var patientId = ArgumentDescription(tool, "patientId");

        Assert.StartsWith("The patient.", patientId, StringComparison.Ordinal);
        Assert.Contains("the Id of one Patient card result", patientId, StringComparison.Ordinal);
        Assert.Contains("search with clinic_patientcardviewsource", patientId, StringComparison.Ordinal);
        Assert.Contains("(Name, DateOfBirth)", patientId, StringComparison.Ordinal);
        Assert.Contains("never guess", patientId, StringComparison.Ordinal);
        Assert.Contains("Take patientName from the same result.", patientId, StringComparison.Ordinal);
        Assert.DoesNotContain("Value:", ArgumentDescription(tool, "reason"), StringComparison.Ordinal);
        Assert.Contains("Before calling, find patientId and patientName with clinic_patientcardviewsource", tool.Definition.Description, StringComparison.Ordinal);

        var lookup = Assert.Single(tool.Lookups);
        Assert.Equal("clinic_patientcardviewsource", lookup.QueryTool);
        Assert.Equal([("patientId", "Id"), ("patientName", "Name")], lookup.Inputs);
    }

    [Fact]
    public void StepTool_ALookupTheCallerCannotSearch_SaysToAskTheUser_AndIsReported()
    {
        // No clinic queryables: the caller cannot see the lookup's query.
        var catalog = Build(Registry(processes: [Referrals()]));
        var tool = Tool(catalog, "referrals_referpatientstep");

        Assert.Contains("which you cannot search: ask the user", ArgumentDescription(tool, "patientId"), StringComparison.Ordinal);
        Assert.Null(Assert.Single(tool.Lookups).QueryTool);
        Assert.Contains("referrals_referpatientstep.patientId -> clinic@1:PatientSource:PatientCardViewSource", catalog.UnresolvedLookups);
    }

    [Fact]
    public void Build_WithoutARegistry_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CreateSut().Build(null!));
    }

    [Fact]
    public void Build_AProcessorThatPublishesNoSteps_HasNoStepTools_AndNoBuiltIns()
    {
        var catalog = Build(Registry(processes: [new ProcessDefinition { Id = "clinic" }]));

        Assert.Empty(catalog.Tools);
        Assert.Empty(catalog.ProcessServices);
    }

    [Fact]
    public void QueryTool_OfAnUndescribedSource_FallsBackToItsName_AndIsReported()
    {
        var bare = new QueryableDefinition
        {
            Id = "PatientSource",
            Bindings = QueryBinding("/clinic/queryable/patients/query"),
            Fields = [Value("Name", description: "The name.") with { Capabilities = new FieldCapabilities { Search = new SearchCapability { Priority = 1, Match = "contains" } } }],
            Views = [new QueryableViewDefinition { Id = "PatientCardViewSource", Result = EmptyResult, Bindings = QueryBinding("/clinic/queryable/patients/views/card/query") }],
        };

        var catalog = Build(Registry(queryables: [bare]));
        var source = Tool(catalog, "clinic_patientsource").Definition;
        var view = Tool(catalog, "clinic_patientcardviewsource").Definition;

        Assert.Equal("PatientSource", source.Title);
        Assert.Equal(". Read-only.", source.Description);
        Assert.Equal("PatientCardViewSource", view.Title);
        Assert.Equal(". A view of PatientSource. Read-only.", view.Description);
        Assert.Equal(["clinic_patientsource", "clinic_patientcardviewsource"], catalog.MissingDescriptions);
        Assert.Contains("Name (contains, The name)", source.InputSchema.GetProperty("properties").GetProperty("searchText").GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.False(source.InputSchema.GetProperty("properties").TryGetProperty("page", out _));
        Assert.False(source.InputSchema.TryGetProperty("required", out _));
    }

    [Fact]
    public void QueryTool_FiltersDescribeEnumsByTheirValues_AndTypesByTheirFormat()
    {
        var patients = Patients() with
        {
            Fields =
            [
                Value("Kind", new ValueSchema { Type = "string", AllowedValues = [new AllowedValueDefinition { Kind = "string", StringValue = "outpatient" }, new AllowedValueDefinition { Kind = "string", StringValue = "inpatient" }] }) with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals"] } } },
                Value("Born", new ValueSchema { Type = "string", Format = "date" }, "Date of birth.") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["between"] } } },
                Value("Ignored") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability() } }
            ]
        };

        var filters = Tool(Build(Registry(queryables: [patients])), "clinic_patientsource")
            .Definition.InputSchema.GetProperty("properties").GetProperty("filters");

        Assert.Equal("Conditions, all of which must match. Fields and their operators: Kind (outpatient|inpatient): equals; Born (date, Date of birth): between. Pass values typed like the field (in/between take several values; isNull/isTrue take none).", filters.GetProperty("description").GetString());
        Assert.Equal(["Kind", "Born"], filters.GetProperty("items").GetProperty("properties").GetProperty("field").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void QueryTool_ListsAtMostFifteenReturnedFields()
    {
        var patients = Patients() with
        {
            Result = Result(Enumerable.Range(1, 16).Select(i => Value($"F{i}")))
        };

        var description = Tool(Build(Registry(queryables: [patients])), "clinic_patientsource").Definition.Description;

        Assert.Contains($"Returns: {string.Join(", ", Enumerable.Range(1, 15).Select(i => $"F{i}"))}, ….", description, StringComparison.Ordinal);
        Assert.DoesNotContain("F16", description, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_WhoseSourceDeclaresAnOptionalUndescribedProcessId_TakesItWithoutProcesses()
    {
        var scoped = Patients() with
        {
            Parameters = [Value("processId")]
        };

        var tool = Tool(Build(Registry(queryables: [scoped])), "clinic_patientsource");
        var properties = tool.Definition.InputSchema.GetProperty("properties");

        Assert.True(tool.ParametersTakeProcessId);
        Assert.Equal(
            "The process this query is for (returned by an earlier step). Also sent with the query so it is recorded with the process.",
            properties.GetProperty("processId").GetProperty("description").GetString());
        Assert.False(tool.Definition.InputSchema.TryGetProperty("required", out _));
        Assert.Contains("Pass the processId of the process you are working on, when there is one.", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_AViewsOptionalParameters_AreNotRequired()
    {
        var patients = Patients() with
        {
            Views =
            [
                new QueryableViewDefinition
                {
                    Id = "PatientCardViewSource", Description = "A card.", Result = EmptyResult,
                    Bindings = QueryBinding("/clinic/queryable/patients/views/card/query"),
                    Parameters = [Value("Since", description: "From this date.")],
                }
            ]
        };

        var schema = Tool(Build(Registry(queryables: [patients])), "clinic_patientcardviewsource").Definition.InputSchema;

        Assert.False(schema.TryGetProperty("required", out _));
        Assert.False(schema.GetProperty("properties").GetProperty("parameters").TryGetProperty("required", out _));
        Assert.Equal("From this date.", schema.GetProperty("properties").GetProperty("parameters").GetProperty("properties").GetProperty("since").GetProperty("description").GetString());
    }

    [Fact]
    public void StepTool_OfAnUndescribedStep_FallsBackToItsName_IsReported_AndListsWhatClosesIt()
    {
        var processor = new ProcessDefinition
        {
            Id = "clinic",
            Steps = [Step("WaitStep", bindings: ExecuteBinding("/clinic/processes/steps/WaitStep")) with
            {
                Availability = Available with { AvailableUntil = ["CloseVisitStep", "CancelVisitStep"] },
            }],
        };

        var catalog = Build(Registry(processes: [processor]));
        var tool = Tool(catalog, "clinic_waitstep");

        Assert.Equal("WaitStep", tool.Definition.Title);
        Assert.Equal("WaitStep", tool.Definition.Annotations?.Title);
        Assert.StartsWith(". Continues an existing process: pass its processId. Changes state.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Equal(["CloseVisitStep", "CancelVisitStep"], tool.ClosedBy);
        Assert.Contains("clinic_waitstep", catalog.MissingDescriptions);
    }

    [Fact]
    public void Build_ManyCapabilitiesDerivingOneName_EachCarriesItsIdentityHash_AndIsReported()
    {
        var processor = Visits() with
        {
            Steps =
            [
                Step("AStep", "A.", ExecuteBinding("/a")),
                Step("BStep", "B.", ExecuteBinding("/b")),
                Step("CStep", "C.", ExecuteBinding("/c")),
                Step("DStep", "D.", ExecuteBinding("/d"))
            ]
        };

        var catalog = CreateSut((_, _) => new ToolName("same", false)).Build(Registry(processes: [processor]));

        string[] steps = ["AStep", "BStep", "CStep", "DStep"];
        Assert.Equal(
            steps.Select(x => Hashed("same", $"clinic|1|step|{x}")),
            catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step).Select(x => x.Definition.Name));
        Assert.Equal(
            steps.Select(x => $"clinic/{x} -> {Hashed("same", $"clinic|1|step|{x}")} (derives same, shared with another capability)"),
            catalog.NameCollisions);
    }

    [Fact]
    public void Build_ACollisionAtTheLengthLimit_KeepsTheNameWithinIt()
    {
        var longName = new string('x', ToolNameBuilder.MaxLength);

        var catalog = CreateSut((_, _) => new ToolName(longName, false)).Build(Registry(queryables: [Patients()]));

        var names = catalog.Tools.Select(x => x.Definition.Name).ToArray();
        Assert.Equal(
            [Hashed(longName, "clinic|1|source|PatientSource"), Hashed(longName, "clinic|1|view|PatientSource|PatientCardViewSource")],
            names);
        Assert.StartsWith(new string('x', ToolNameBuilder.MaxLength - 9) + "_", names[0], StringComparison.Ordinal);
        Assert.All(names, x => Assert.True(x.Length <= ToolNameBuilder.MaxLength));
    }

    [Fact]
    public void StepTool_ALookupOfASource_FindsItsQueryTool_AmongToolsOfOtherServicesSourcesAndViews()
    {
        var appointments = new QueryableDefinition { Id = "AppointmentSource", Description = "Appointments.", Bindings = QueryBinding("/clinic/queryable/appointments/query") };
        var billingPatients = Patients() with { Bindings = QueryBinding("/billing/queryable/patients/query"), Views = [] };
        var alpha = new ProcessDefinition { Id = "alpha", InitialSteps = ["PingStep"], Steps = [Step("PingStep", "Pings.", ExecuteBinding("/alpha/processes/steps/PingStep"))] };
        var referrals = Referrals() with
        {
            Steps = [Referrals().Steps[0] with { Inputs = [Value("PatientId", description: "The patient.") with { ValueSource = Lookup("clinic", "PatientSource", "Id") }] }],
        };

        var tool = Tool(Build(Document(
            [Service("clinic", processes: [], queryables: [appointments, Patients()]),
             Service("billing", queryables: [billingPatients]), Service("alpha", processes: [alpha]), Service("referrals", processes: [referrals])])),
            "referrals_referpatientstep");

        var lookup = Assert.Single(tool.Lookups);
        Assert.Equal("clinic_patientsource", lookup.QueryTool);
        Assert.Equal("Patients", lookup.QueryTitle);
        Assert.Null(lookup.View);
        Assert.Empty(lookup.Display);
        Assert.Equal(
            "The patient. Value: the Id of one Patients result. Ask the user for details that identify the record, search with clinic_patientsource, show the matches and let the user pick one; never guess or invent it.",
            ArgumentDescription(tool, "patientId"));
    }

    [Fact]
    public void StepTool_TwoVersionsOfOneQueryService_ResolvesOnlyThePinnedVersion()
    {
        var catalog = Build(Document([Service("clinic", "0", queryables: [Patients()]),
            Service("clinic", "1", queryables: [Patients()]), Service("referrals", processes: [Referrals()])]));
        var lookup = Assert.Single(Tool(catalog, "referrals_referpatientstep").Lookups);

        Assert.Equal("1", lookup.ServiceVersion);
        Assert.NotNull(lookup.QueryTool);
        Assert.Equal("1", Tool(catalog, lookup.QueryTool).ServiceVersion);
    }

    [Fact]
    public void StepTool_AViewLookupDoesNotFallBackToTheVisibleDirectSource_WhenTheViewIsRestricted()
    {
        var full = Registry(processes: [Referrals()], queryables: [Patients()]);
        var caller = Registry(processes: [Referrals()], queryables: [Patients() with { Views = [] }]);

        var catalog = CreateSut().Build(caller, full);
        var tool = Tool(catalog, "referrals_referpatientstep");
        var lookup = Assert.Single(tool.Lookups);

        Assert.NotNull(catalog.Find("clinic_patientsource"));
        Assert.Null(catalog.Find("clinic_patientcardviewsource"));
        Assert.Null(lookup.QueryTool);
        Assert.Equal("PatientCardViewSource", lookup.View);
        Assert.Equal(
            ["referrals_referpatientstep.patientId -> clinic@1:PatientSource:PatientCardViewSource", "referrals_referpatientstep.patientName -> clinic@1:PatientSource:PatientCardViewSource"],
            catalog.UnresolvedLookups);
        Assert.Contains("which you cannot search: ask the user", ArgumentDescription(tool, "patientId"), StringComparison.Ordinal);
        Assert.DoesNotContain("search with clinic_patientsource", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void StepTool_ADirectSourceLookupDoesNotUseAVisibleView_WhenDirectAccessIsRestricted()
    {
        var referrals = Referrals() with
        {
            Steps = [Referrals().Steps[0] with { Inputs = [Value("PatientId", description: "The patient.") with { ValueSource = Lookup("clinic", "PatientSource", "Id", view: null) }] }],
        };
        var full = Registry(processes: [referrals], queryables: [Patients()]);
        var caller = Registry(processes: [referrals], queryables: [Patients(queryUrl: null)]);

        var catalog = CreateSut().Build(caller, full);
        var tool = Tool(catalog, "referrals_referpatientstep");

        Assert.NotNull(catalog.Find("clinic_patientcardviewsource"));
        Assert.Null(catalog.Find("clinic_patientsource"));
        Assert.Null(Assert.Single(tool.Lookups).QueryTool);
        Assert.Equal(["referrals_referpatientstep.patientId -> clinic@1:PatientSource"], catalog.UnresolvedLookups);
        Assert.Contains("which you cannot search: ask the user", ArgumentDescription(tool, "patientId"), StringComparison.Ordinal);
        Assert.DoesNotContain("clinic_patientcardviewsource", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void StepTool_ALookupOfASourceTheCallerCannotSearch_NamesTheSource()
    {
        var referrals = Referrals() with
        {
            Steps = [Referrals().Steps[0] with { Inputs = [Value("PatientId") with { ValueSource = Lookup("clinic", "PatientSource", "Id") }] }],
        };

        var catalog = Build(Registry(processes: [Visits(), referrals]));
        var tool = Tool(catalog, "referrals_referpatientstep");

        Assert.Equal(["referrals_referpatientstep.patientId -> clinic@1:PatientSource"], catalog.UnresolvedLookups);
        Assert.Equal("Value: a PatientSource result's Id on clinic version 1, which you cannot search: ask the user.", ArgumentDescription(tool, "patientId"));
        Assert.Contains(" patientId come from PatientSource on clinic version 1, which you cannot search: ask the user.", tool.Definition.Description, StringComparison.Ordinal);
    }

    // #524: a lookup whose query the caller may not use is left out of the registry with a notice; the
    // argument says the user lacks access, without naming the query.
    [Fact]
    public void StepTool_AnInputWhoseLookupTheCallerMayNotUse_SaysSo_WithoutNamingTheQuery()
    {
        var referrals = Referrals() with
        {
            Steps = [Referrals().Steps[0] with { Inputs = [Value("PatientId", description: "The patient.") with
            {
                Notice = new NoticeDefinition { Code = "pro_not_permitted", Message = "You do not have access to the query that fills this input." },
            }] }],
        };

        var tool = Tool(Build(Registry(processes: [Visits(), referrals])), "referrals_referpatientstep");

        Assert.Empty(tool.Lookups);
        Assert.Equal(
            "The patient. Value: comes from a search the user does not have access to (pro_not_permitted). Tell the user; never guess or invent it.",
            ArgumentDescription(tool, "patientId"));
    }

    [Fact]
    public void StepTool_ALookupThroughAViewTheCallerCannotSearch_NamesTheView()
    {
        var tool = Tool(Build(Registry(processes: [Referrals()])), "referrals_referpatientstep");

        Assert.Contains(" patientId and patientName come from PatientCardViewSource on clinic version 1, which you cannot search: ask the user.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.StartsWith("The patient. Value: a PatientCardViewSource result's Id on clinic version 1", ArgumentDescription(tool, "patientId"), StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_MarkClassifiedReturnedStepFields_AndDescribedClassifiedParameters()
    {
        var pii = Classes("Clinic:PII", "PHI");
        var visits = Visits() with
        {
            Steps = [Visits().Steps[0] with
            {
                Inputs = [Value("Phone") with { Classifications = pii }],
                Result = ResultValue([Value("VisitId"), Value("Phone") with { Classifications = pii }]),
            }],
        };
        var patients = Patients() with
        {
            Parameters = [Value("Ssn", description: " The SSN. ") with { Classifications = pii }],
        };

        var catalog = Build(Registry(processes: [visits], queryables: [patients]));
        var step = Tool(catalog, "clinic_startvisitstep").Definition;
        var query = Tool(catalog, "clinic_patientsource").Definition;

        Assert.Contains("Returns: VisitId, Phone (PII, PHI).", step.Description, StringComparison.Ordinal);
        Assert.Equal("Sensitive (PII, PHI).", step.InputSchema.GetProperty("properties").GetProperty("phone").GetProperty("description").GetString());
        Assert.Equal("The SSN. Sensitive (PII, PHI).", query.InputSchema.GetProperty("properties").GetProperty("parameters").GetProperty("properties").GetProperty("ssn").GetProperty("description").GetString());
    }

    [Fact]
    public void StepTool_AFieldWithoutAnyHint_HasNoDescription()
    {
        var visits = Visits() with
        {
            InitialSteps = ["NoteStep"],
            Steps = [Step("NoteStep", "Adds a note.", ExecuteBinding("/clinic/processes/steps/NoteStep")) with { Inputs = [Value("Note")] }]
        };

        var tool = Tool(Build(Registry(processes: [visits])), "clinic_notestep");

        Assert.False(tool.Definition.InputSchema.GetProperty("properties").GetProperty("note").TryGetProperty("description", out _));
        Assert.False(tool.Definition.InputSchema.TryGetProperty("required", out _));
    }

    [Fact]
    public void StepTool_ALookupThatIsNotListedAtTheFrontDoor_StaysUnlisted_WhenUnresolved()
    {
        var catalog = CreateSut(listing: McpToolListing.FrontDoor).Build(Registry(processes: [Referrals()]));

        Assert.True(Tool(catalog, "referrals_referpatientstep").Listed);
        Assert.Empty(catalog.UnknownListedTools);
        Assert.Equal(2, catalog.UnresolvedLookups.Count);
    }

    [Fact]
    public void StepTool_ALookupOfAnUnknownView_IsUnresolved()
    {
        var catalog = Build(Registry(processes: [Referrals("NoSuchView")], queryables: [Patients()]));

        Assert.Equal(2, catalog.UnresolvedLookups.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Build_AViewWithoutExactlyOnePublishedQueryOperation_IsNotCallableEvenWhenItsSourceIs(int operations)
    {
        var binding = Patients().Views[0].Bindings.Single();
        var patients = Patients() with { Views = [Patients().Views[0] with { Bindings = Enumerable.Repeat(binding, operations).ToArray() }] };
        var catalog = Build(Registry(queryables: [patients]));

        Assert.NotNull(catalog.Find("clinic_patientsource"));
        Assert.Null(catalog.Find("clinic_patientcardviewsource"));
    }

    [Fact]
    public void QueryTool_OptionalDeclaredProcessIdAndOtherParameters_StaySeparateAndOptional()
    {
        var patients = Patients() with { Parameters = [Value("ProcessId", description: "The visit."), Value("ClinicId", description: "The clinic.")] };
        var tool = Tool(Build(Registry(processes: [Visits()], queryables: [patients])), "clinic_patientsource");
        var schema = tool.Definition.InputSchema;
        var properties = schema.GetProperty("properties");

        Assert.True(tool.ParametersTakeProcessId);
        Assert.False(schema.TryGetProperty("required", out _));
        Assert.Equal("The visit. Also sent with the query so it is recorded with the process.", properties.GetProperty("processId").GetProperty("description").GetString());
        Assert.Equal(["clinicId"], properties.GetProperty("parameters").GetProperty("properties").EnumerateObject().Select(x => x.Name));
        Assert.False(properties.GetProperty("parameters").TryGetProperty("required", out _));
        Assert.Contains("Pass the processId of the process you are working on, when there is one.", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewTool_ClassifiedResultListsItsOwnClassification_WithoutInheritingTheSources()
    {
        var patients = Patients() with
        {
            Result = Result([Value("Id") with { Classifications = Classes("Clinic:PHI") }]),
            Views = [Patients().Views[0] with { Result = Result([Value("Card", description: "The printable card.") with { Classifications = Classes("Clinic:PII") }]) }],
        };
        var catalog = Build(Registry(queryables: [patients]));
        var view = Tool(catalog, "clinic_patientcardviewsource");

        Assert.Contains("Returns: Card (PII).", view.Definition.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("PHI", view.Definition.Description, StringComparison.Ordinal);
        Assert.Equal("The printable card.", view.OutputDescriptions["card"]);
        Assert.Contains("Returns: Id (PHI).", Tool(catalog, "clinic_patientsource").Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_MissingDescriptionsOfOptionalParametersAndDistinctQueryFields_AreReportedOnce()
    {
        var patients = Patients() with
        {
            Parameters = [Value("Since")],
            Fields =
            [
                Value("Id") with { Capabilities = new FieldCapabilities { Filter = new FilterCapability { Operators = ["equals"] }, Search = new SearchCapability { Priority = 1, Match = "exact" }, Sort = new SortCapability { Directions = ["ascending"] } } },
                Value("Name") with { Capabilities = new FieldCapabilities { Sort = new SortCapability { Directions = ["descending"] } } },
            ],
        };
        var catalog = Build(Registry(queryables: [patients]));

        Assert.Equal(["clinic.PatientSource.Id", "clinic.PatientSource.Name", "clinic_patientsource.parameters.since"], catalog.MissingDescriptions);
        Assert.False(Tool(catalog, "clinic_patientsource").Definition.InputSchema.TryGetProperty("required", out _));
    }

    [Fact]
    public void Build_SourceAndStepNameCollision_StaysStableWhenTheCallerCanOnlySeeTheStep()
    {
        var sut = CreateSut((_, type) => new ToolName(type is "PatientSource" or "StartVisitStep" ? "clinic_entry" : $"clinic_{type}".ToLowerInvariant(), false));
        var full = Registry(processes: [Visits()], queryables: [Patients()]);
        var caller = Registry(processes: [Visits()]);
        var name = Hashed("clinic_entry", "clinic|1|step|StartVisitStep");

        var catalog = sut.Build(caller, full);

        Assert.Equal(name, Tool(catalog, name).Definition.Name);
        Assert.True(Tool(catalog, name).IsInitial);
        Assert.Null(catalog.Find(Hashed("clinic_entry", "clinic|1|source|PatientSource")));
        Assert.Single(catalog.NameCollisions, x => x.Contains($"StartVisitStep -> {name}", StringComparison.Ordinal));
    }

    [Fact]
    public void StepTool_RepeatableContinuingStepWithConfirmation_RemainsNonIdempotentWhenFormsAreEnabled()
    {
        var visits = Visits() with
        {
            Steps = [Visits().Steps[2] with { Behavior = Operation with { Repeatable = true, RequiresConfirmation = true } }],
        };
        var tool = Tool(CreateSut(requireConfirmation: true).Build(Registry(processes: [visits])), "clinic_closevisitstep");

        Assert.False(tool.IsInitial);
        Assert.True(tool.Repeatable);
        Assert.False(tool.Definition.Annotations?.IdempotentHint);
        Assert.True(tool.RequiresConfirmation);
        Assert.Contains("Continues an existing process: pass its processId.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("it runs only when they accept", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Equal(["processId"], tool.Definition.InputSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void FrontDoor_OnlyListsCallerVisibleConfiguredTools_AndDoesNotExposeHiddenNames()
    {
        var full = Registry(processes: [Visits(), Referrals()], queryables: [Patients()]);
        var caller = Registry(processes: [Visits() with { InitialSteps = [], Steps = [Visits().Steps[2]] }], queryables: [Patients() with { Views = [] }]);
        var catalog = CreateSut(listing: McpToolListing.FrontDoor, listedTools: ["clinic_closevisitstep", "referrals_referpatientstep"]).Build(caller, full);

        Assert.True(Tool(catalog, "clinic_closevisitstep").Listed);
        Assert.False(Tool(catalog, "clinic_patientsource").Listed);
        Assert.Null(catalog.Find("referrals_referpatientstep"));
        Assert.Equal(["referrals_referpatientstep"], catalog.UnknownListedTools);
        Assert.Equal(["clinic_closevisitstep", "answer_information_request", "get_process_state", "search_tools", "describe_tool", "call_tool"], Listed(catalog));
    }
}

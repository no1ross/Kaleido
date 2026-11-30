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
        schemas.Setup(x => x.ForValue(It.IsAny<DataTypeMetadata>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<ConstraintMetadata>?>()))
            .Returns((DataTypeMetadata type, string? description, IReadOnlyCollection<ConstraintMetadata>? _) =>
                description is null
                    ? new JsonObject { ["type"] = type.Type }
                    : new JsonObject { ["type"] = type.Type, ["description"] = description });
        schemas.Setup(x => x.IsRequired(It.IsAny<IReadOnlyCollection<ConstraintMetadata>?>()))
            .Returns((IReadOnlyCollection<ConstraintMetadata>? constraints) => constraints?.Any(c => c.Type == "Required") == true);

        return new ToolCatalogBuilder(
            names.Object,
            schemas.Object,
            new KaleidoMcpOptions { Instructions = "test", ToolListing = listing, ListedTools = listedTools ?? [], RequireConfirmation = requireConfirmation });
    }

    private static readonly DataTypeMetadata Text = new("string");

    private static RegistryTransportBindings QueryBinding(string path) => new()
    {
        Http = [new RegistryHttpOperation { Operation = "query", Method = "POST", Path = path }],
    };

    private static RegistryTransportBindings ExecuteBinding(string path) => new()
    {
        Http = [new RegistryHttpOperation { Operation = "execute", Method = "POST", Path = path }],
    };

    private static QueryableRegistryItem Patients(string? queryUrl = "/clinic/queryable/patients/query") => new()
    {
        ServiceName = "clinic",
        ServiceVersion = "1",
        Name = "PatientSource",
        DisplayName = "Patients",
        Description = "Patients registered at the clinic",
        Source = "EHR",
        Bindings = queryUrl is null ? new RegistryTransportBindings() : QueryBinding(queryUrl),
        Pageable = new QueryableRegistryPaging(25, 100),
        Fields =
        [
            new QueryableRegistryField { Name = "Id", Description = "The id.", DataType = new DataTypeMetadata("integer"), IsFilterable = true, FilterOperators = ["equals", "in"] },
            new QueryableRegistryField { Name = "Name", DataType = Text, IsSearchable = true, SearchPriority = 1, MatchMode = "contains", IsSortable = true }
        ],
        Parameters = [new QueryableRegistryParameter { Name = "ClinicId", Description = "The clinic.", DataType = Text, Constraints = [new ConstraintMetadata { Type = "Required" }] }],
        OutputFields = [new QueryableRegistryOutputField { Name = "Id", DataType = Text }, new QueryableRegistryOutputField { Name = "Name", DataType = Text }],
        Views =
        [
            new QueryableRegistryViewItem { Name = "PatientCardViewSource", DisplayName = "Patient card", Description = "A card.", Bindings = QueryBinding("/clinic/queryable/patients/views/card/query") }
        ]
    };

    private static ProcessRegistryItem Visits() => new()
    {
        ServiceName = "clinic",
        Name = "clinic",
        Steps =
        [
            new ProcessStepResponse
            {
                Name = "StartVisitStep",
                DisplayName = "Start visit",
                Description = "Opens a visit",
                IsInitial = true,
                Bindings = ExecuteBinding("/clinic/processes/steps/StartVisitStep"),
                Fields =
                [
                    new ProcessFieldMetadata { Name = "PatientId", Description = "The patient.", DisplayName = "Patient", Prompt = "Which patient?", DataType = new DataTypeMetadata("integer"), Constraints = [new ConstraintMetadata { Type = "Required" }] },
                    new ProcessFieldMetadata { Name = "Reason", DataType = Text }
                ],
                Result = new ProcessStepResultMetadata { OutputFields = [new ProcessOutputFieldMetadata { Name = "VisitId", DataType = Text }] }
            },
            new ProcessStepResponse { Name = "VisitQuestionsStep", IsInformationStep = true, Bindings = ExecuteBinding("/clinic/processes/steps/VisitQuestionsStep") },
            new ProcessStepResponse { Name = "CloseVisitStep", Description = "Closes the visit", Bindings = ExecuteBinding("/clinic/processes/steps/CloseVisitStep") }
        ]
    };

    private static ToolCatalog Build(KaleidoRegistry registry) => CreateSut().Build(registry);

    private static KaleidoTool Tool(ToolCatalog catalog, string name) =>
        catalog.Find(name) ?? throw new Xunit.Sdk.XunitException($"No tool {name}; have {string.Join(", ", catalog.Tools.Select(x => x.Definition.Name))}");

    [Fact]
    public void Build_MakesQueryToolsForSourcesAndViews_StepToolsForOrdinarySteps_AndTheBuiltIns()
    {
        var catalog = Build(new KaleidoRegistry { Revision = "r7", Queryables = [Patients()], Processes = [Visits()] });

        Assert.Equal(
            ["clinic_patientsource", "clinic_patientcardviewsource", "clinic_closevisitstep", "clinic_startvisitstep", "answer_information_request", "get_process_state"],
            catalog.Tools.Select(x => x.Definition.Name));
        Assert.Equal("r7", catalog.Revision);
        Assert.Equal(["clinic"], catalog.ProcessServices);
    }

    [Fact]
    public void Build_TwoVersionsOfOneCapability_HaveDistinctToolsPinnedToTheirPublishedRoutes()
    {
        static ProcessRegistryItem VersionedVisits(string version) => Visits() with
        {
            ServiceVersion = version,
            Steps = [.. (Visits().Steps ?? []).Select(x => x with { Bindings = ExecuteBinding($"/clinic/{version}/processes/steps/{x.Name.ToLowerInvariant()}") })],
        };
        var catalog = Build(new KaleidoRegistry { Processes = [VersionedVisits("1"), VersionedVisits("2")] });

        var tools = catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step && x.CapabilityName == "StartVisitStep").OrderBy(x => x.ServiceVersion, StringComparer.Ordinal).ToArray();

        Assert.Equal(["1", "2"], tools.Select(x => x.ServiceVersion));
        Assert.Equal(2, tools.Select(x => x.Definition.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["/clinic/1/processes/steps/startvisitstep", "/clinic/2/processes/steps/startvisitstep"],
            tools.Select(x => catalog.FindStepMetadata(x.Service, x.CapabilityName, x.ServiceVersion)?.Bindings.Http.Single().Path));
        Assert.Equal(["clinic"], catalog.ProcessServices);
    }

    [Fact]
    public void AnswerInformationRequest_AcceptsTheVersionPublishedWithThePendingQuestions()
    {
        var catalog = Build(new KaleidoRegistry { Processes = [Visits() with { ServiceVersion = "1" }] });
        var properties = Tool(catalog, ToolCatalogBuilder.AnswerInformationRequestTool).Definition.InputSchema.GetProperty("properties");

        Assert.Equal("string", properties.GetProperty("serviceVersion").GetProperty("type").GetString());
    }

    [Fact]
    public void GetProcessState_AllowsAnExplicitServiceVersionForOlderProcesses()
    {
        var catalog = Build(new KaleidoRegistry { Processes = [Visits() with { ServiceVersion = "1" }] });
        var properties = Tool(catalog, ToolCatalogBuilder.GetProcessStateTool).Definition.InputSchema.GetProperty("properties");

        Assert.Equal("string", properties.GetProperty("serviceVersion").GetProperty("type").GetString());
    }

    [Fact]
    public void Build_InformationSteps_AreNeverTools()
    {
        var catalog = Build(new KaleidoRegistry { Processes = [Visits()] });

        Assert.Null(catalog.Find("clinic_visitquestionsstep"));
        Assert.Null(catalog.FindStep("clinic", "VisitQuestionsStep"));
        Assert.True(catalog.FindStepMetadata("clinic", "VisitQuestionsStep", serviceVersion: null)?.IsInformationStep);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Build_WithoutExactlyOnePublishedQueryOperation_DoesNotOfferAnUncallableSource(int operations)
    {
        var query = new RegistryHttpOperation { Operation = "query", Method = "POST", Path = "/clinic/1/queryable/patients/query" };
        var source = Patients() with { Bindings = new RegistryTransportBindings { Http = Enumerable.Repeat(query, operations).ToArray() }, Views = [] };

        Assert.Null(Build(new KaleidoRegistry { Queryables = [source] }).Find("clinic_patientsource"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Build_WithoutExactlyOnePublishedExecuteOperation_DoesNotOfferAnUncallableStep(int operations)
    {
        var execute = new RegistryHttpOperation { Operation = "execute", Method = "POST", Path = "/clinic/1/processes/steps/startvisitstep" };
        var step = Visits().Steps?.First(x => x.Name == "StartVisitStep") ?? throw new Xunit.Sdk.XunitException("No start step.");
        var processor = Visits() with { Steps = [step with { Bindings = new RegistryTransportBindings { Http = Enumerable.Repeat(execute, operations).ToArray() } }] };

        Assert.Null(Build(new KaleidoRegistry { Processes = [processor] }).Find("clinic_startvisitstep"));
    }

    [Fact]
    public void Build_WithoutProcesses_HasNoBuiltInTools()
    {
        var catalog = Build(new KaleidoRegistry { Queryables = [Patients()] });

        Assert.Null(catalog.Find(ToolCatalogBuilder.AnswerInformationRequestTool));
        Assert.Null(catalog.Find(ToolCatalogBuilder.GetProcessStateTool));
    }

    [Fact]
    public void Build_ASourceWithoutAPublishedQueryBinding_HasOnlyItsViews()
    {
        var catalog = Build(new KaleidoRegistry { Queryables = [Patients(queryUrl: null)] });

        Assert.Null(catalog.Find("clinic_patientsource"));
        Assert.NotNull(catalog.Find("clinic_patientcardviewsource"));
    }

    [Fact]
    public void QueryTool_IsReadOnly_Described_AndNamesThePublishedSource()
    {
        var tool = Tool(Build(new KaleidoRegistry { Queryables = [Patients()] }), "clinic_patientsource");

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
            OutputFields = [new QueryableRegistryOutputField { Name = "Id", Description = " The patient's id. ", DataType = Text }, new QueryableRegistryOutputField { Name = "Name", DataType = Text }],
            Views = [Patients().Views.First() with { OutputFields = [new QueryableRegistryOutputField { Name = "Card", Description = "The printed card.", DataType = Text }] }],
        };
        var visits = Visits() with
        {
            Steps = [(Visits().Steps ?? []).First() with { Result = new ProcessStepResultMetadata { OutputFields = [new ProcessOutputFieldMetadata { Name = "VisitId", Description = "The visit opened.", DataType = Text }] } }],
        };

        var catalog = Build(new KaleidoRegistry { Queryables = [patients], Processes = [visits] });

        var source = Tool(catalog, "clinic_patientsource").OutputDescriptions;
        Assert.Equal("The patient's id.", source["id"]);
        Assert.False(source.ContainsKey("Name"));
        Assert.Equal("The printed card.", Tool(catalog, "clinic_patientcardviewsource").OutputDescriptions["card"]);
        Assert.Equal("The visit opened.", Tool(catalog, "clinic_startvisitstep").OutputDescriptions["visitId"]);
    }

    [Fact]
    public void QueryTool_SchemaOffersOnlyWhatTheSourceSupports()
    {
        var properties = Tool(Build(new KaleidoRegistry { Queryables = [Patients()] }), "clinic_patientsource")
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
    public void QueryTool_WithARequiredParameter_RequiresParameters()
    {
        var schema = Tool(Build(new KaleidoRegistry { Queryables = [Patients()] }), "clinic_patientsource").Definition.InputSchema;

        Assert.Equal(["parameters"], schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void QueryTool_WithoutProcesses_HasNoProcessId()
    {
        var tool = Tool(Build(new KaleidoRegistry { Queryables = [Patients()] }), "clinic_patientsource");

        Assert.False(tool.Definition.InputSchema.GetProperty("properties").TryGetProperty("processId", out _));
        Assert.DoesNotContain("processId", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_WhereProcessesExist_TakesAnOptionalTopLevelProcessId()
    {
        var tool = Tool(Build(new KaleidoRegistry { Queryables = [Patients()], Processes = [Visits()] }), "clinic_patientsource");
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
            Parameters = [new QueryableRegistryParameter { Name = "ProcessId", Description = "The visit this search is for.", DataType = Text, Constraints = [new ConstraintMetadata { Type = "Required" }] }]
        };

        var tool = Tool(Build(new KaleidoRegistry { Queryables = [scoped], Processes = [Visits()] }), "clinic_patientsource");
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
        var tool = Tool(Build(new KaleidoRegistry { Queryables = [Patients()] }), "clinic_patientcardviewsource");

        Assert.Equal(("clinic", "PatientSource", "PatientCardViewSource"), (tool.Service, tool.SourceName, tool.ViewName));
        Assert.Contains("A view of Patients.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.True(tool.Definition.InputSchema.GetProperty("properties").TryGetProperty("searchText", out _));
    }

    [Fact]
    public void StepTool_ChangesState_TakesAProcessId_AndTheStepsFields()
    {
        var tool = Tool(Build(new KaleidoRegistry { Processes = [Visits()] }), "clinic_startvisitstep");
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
        var tool = Tool(Build(new KaleidoRegistry { Processes = [Visits()] }), "clinic_startvisitstep");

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
        var tool = Tool(Build(new KaleidoRegistry { Processes = [Visits()] }), "clinic_closevisitstep");

        Assert.True(tool.Definition.Annotations?.IdempotentHint);
    }

    [Fact]
    public void StepTool_TheDeclaredBehavior_MapsToTheAnnotationsAndTheDescription()
    {
        var processor = new ProcessRegistryItem
        {
            ServiceName = "billing",
            Name = "billing",
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "ChargeCardStep",
                    Description = "Charges the card",
                    IsInitial = true,
                    Repeatable = true,
                    Destructive = true,
                    External = true,
                    RequiresConfirmation = true,
                    Bindings = ExecuteBinding("/billing/processes/steps/ChargeCardStep"),
                },
            ],
        };

        var tool = Tool(Build(new KaleidoRegistry { Processes = [processor] }), "billing_chargecardstep");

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
        var processor = new ProcessRegistryItem
        {
            ServiceName = "billing",
            Name = "billing",
            Steps = [new ProcessStepResponse { Name = "ChargeCardStep", IsInitial = true, RequiresConfirmation = true, Bindings = ExecuteBinding("/billing/processes/steps/ChargeCardStep") }],
        };

        var tool = Tool(CreateSut(requireConfirmation: true).Build(new KaleidoRegistry { Processes = [processor] }), "billing_chargecardstep");

        Assert.Contains("The user is asked to confirm in a form before it runs", tool.Definition.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("Ask the user to confirm", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_MarkClassifiedInputsParametersAndReturnedFieldsAsSensitive()
    {
        string[] phi = ["Clinic:PHI"];
        var visits = Visits() with
        {
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "StartVisitStep",
                    Description = "Opens a visit",
                    IsInitial = true,
                    Bindings = ExecuteBinding("/clinic/processes/steps/StartVisitStep"),
                    Fields = [new ProcessFieldMetadata { Name = "PatientName", Description = "The patient's name.", DataType = Text, Classifications = phi }],
                },
            ],
        };
        var patients = Patients() with
        {
            Parameters = [new QueryableRegistryParameter { Name = "Ssn", DataType = Text, Classifications = phi }],
            OutputFields = [new QueryableRegistryOutputField { Name = "Id", DataType = Text }, new QueryableRegistryOutputField { Name = "Name", DataType = Text, Classifications = phi }],
        };
        var catalog = Build(new KaleidoRegistry { Queryables = [patients], Processes = [visits] });

        var step = Tool(catalog, "clinic_startvisitstep").Definition;
        var query = Tool(catalog, "clinic_patientsource").Definition;

        Assert.Equal("The patient's name. Sensitive (PHI).", step.InputSchema.GetProperty("properties").GetProperty("patientName").GetProperty("description").GetString());
        Assert.Equal("Sensitive (PHI).", query.InputSchema.GetProperty("properties").GetProperty("parameters").GetProperty("properties").GetProperty("ssn").GetProperty("description").GetString());
        Assert.Contains("Returns: Id, Name (PHI).", query.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void StepTool_ThatIsNotInitial_RequiresTheProcessId()
    {
        var tool = Tool(Build(new KaleidoRegistry { Processes = [Visits()] }), "clinic_closevisitstep");

        Assert.Equal(["processId"], tool.Definition.InputSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("pass its processId", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInTools_OfferTheServicesThatHaveProcesses()
    {
        var catalog = Build(new KaleidoRegistry { Processes = [Visits()] });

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
        var catalog = Build(new KaleidoRegistry { Queryables = [Patients()], Processes = [Visits()] });

        Assert.Contains("clinic.PatientSource.Name", catalog.MissingDescriptions);
        Assert.Contains("clinic_startvisitstep.reason", catalog.MissingDescriptions);
        Assert.DoesNotContain("clinic_startvisitstep.patientId", catalog.MissingDescriptions);
    }

    // The source and its view share the query context's fields: a missing field description is
    // reported once for the field, not once per tool.
    [Fact]
    public void Build_ReportsAMissingFieldDescriptionOnce()
    {
        var catalog = Build(new KaleidoRegistry { Queryables = [Patients()] });

        Assert.Single(catalog.MissingDescriptions, x => x.EndsWith(".Name", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_ExplainsSearchOnlyAndSortOnlyFields()
    {
        var patients = Patients() with
        {
            Fields =
            [
                new QueryableRegistryField { Name = "Id", Description = "The id.", DataType = new DataTypeMetadata("integer"), IsFilterable = true, FilterOperators = ["equals"], IsSearchable = true, SearchPriority = 2, MatchMode = "exact" },
                new QueryableRegistryField { Name = "Name", Description = "The patient's full name.", DataType = Text, IsSearchable = true, SearchPriority = 1, MatchMode = "contains" },
                new QueryableRegistryField { Name = "Born", Description = "The date of birth.", DataType = Text, IsSortable = true },
            ],
        };

        var schema = Tool(Build(new KaleidoRegistry { Queryables = [patients] }), "clinic_patientsource").Definition.InputSchema.GetProperty("properties");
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

        var catalog = sut.Build(new KaleidoRegistry { Processes = [Visits()] });
        var names = catalog.Tools.Select(x => x.Definition.Name).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("same", names);
        Assert.Contains(Hashed("same", "clinic|step|StartVisitStep"), names);
        Assert.Contains(Hashed("same", "clinic|step|CloseVisitStep"), names);
        Assert.Contains(catalog.TruncatedNames, x => x.Contains("CloseVisitStep", StringComparison.Ordinal));
        Assert.Equal(2, catalog.NameCollisions.Count);
    }

    // #435: neither side of a collision keeps the plain name, so it can never move from one to the other.
    [Fact]
    public void Build_ASourceAndItsViewWithTheSameName_BothCarryTheirIdentityHash()
    {
        var sut = CreateSut((service, type) => new ToolName("clinic_patient", false));

        var catalog = sut.Build(new KaleidoRegistry { Queryables = [Patients()] });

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
        var everything = new KaleidoRegistry { Queryables = [Patients()] };
        var viewOnly = new KaleidoRegistry { Queryables = [Patients(queryUrl: null)] };

        var full = sut.Build(everything, everything);
        var limited = sut.Build(viewOnly, everything);

        var view = Hashed("clinic_patient", "clinic|1|view|PatientSource|PatientCardViewSource");
        Assert.Equal(view, Assert.Single(limited.Tools).Definition.Name);
        Assert.Contains(full.Tools, x => x.Definition.Name == view);
        Assert.DoesNotContain(full.Tools.Concat(limited.Tools), x => x.Definition.Name == "clinic_patient");
    }

    [Fact]
    public void Build_AUniqueName_StaysPlain_WhateverElseTheRegistryHolds()
    {
        var sut = CreateSut();
        var registry = new KaleidoRegistry { Processes = [Visits()], Queryables = [Patients()] };

        var catalog = sut.Build(new KaleidoRegistry { Processes = [Visits()] }, registry);

        Assert.Contains(catalog.Tools, x => x.Definition.Name == "clinic_startvisitstep");
        Assert.Empty(catalog.NameCollisions);
    }

    [Fact]
    public void Build_ACapabilityDerivingABuiltInToolName_CarriesItsIdentityHash()
    {
        var sut = CreateSut((service, type) => new ToolName(type == "CloseVisitStep" ? ToolCatalogBuilder.GetProcessStateTool : $"{service}_{type}".ToLowerInvariant(), false));

        var catalog = sut.Build(new KaleidoRegistry { Processes = [Visits()] });

        Assert.Equal(KaleidoToolKind.GetProcessState, Assert.Single(catalog.Tools, x => x.Definition.Name == ToolCatalogBuilder.GetProcessStateTool).Kind);
        Assert.Contains(catalog.Tools, x => x.Definition.Name == Hashed(ToolCatalogBuilder.GetProcessStateTool, "clinic|step|CloseVisitStep"));
    }

    // A capability missing from the unfiltered registry (the snapshot changed between the two reads) is
    // named by the same rule within the catalog: plain when unique, hashed when its base is taken or a
    // built-in tool's, and lengthened when even its hashed name is already used.
    [Fact]
    public void Build_ACapabilityMissingFromTheNameScope_IsNamedByTheSameRule_WithinTheCatalog()
    {
        var taken = Hashed("x", "clinic|step|CStep");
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
                new ProcessStepResponse { Name = "AStep", Description = "A.", Bindings = ExecuteBinding("/a") },
                new ProcessStepResponse { Name = "BStep", Description = "B.", Bindings = ExecuteBinding("/b") },
                new ProcessStepResponse { Name = "CStep", Description = "C.", Bindings = ExecuteBinding("/c") },
                new ProcessStepResponse { Name = "DStep", Description = "D.", Bindings = ExecuteBinding("/d") },
                new ProcessStepResponse { Name = "EStep", Description = "E.", Bindings = ExecuteBinding("/e") }
            ]
        };
        var scope = new KaleidoRegistry { Processes = [processor with { Steps = processor.Steps!.Take(2).ToArray() }] };

        var catalog = sut.Build(new KaleidoRegistry { Processes = [processor] }, scope);

        var names = catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step).Select(x => x.Definition.Name).ToArray();
        Assert.Equal(
            [
                taken,
                "x",
                Hashed("x", "clinic|step|CStep#1"),
                Hashed(ToolCatalogBuilder.GetProcessStateTool, "clinic|step|DStep"),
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
        var hashedP = Hashed("y", "clinic|step|PStep");
        var sut = CreateSut((_, type) => new ToolName(type == "RStep" ? hashedP : "y", false));
        var processor = Visits() with
        {
            Steps =
            [
                new ProcessStepResponse { Name = "PStep", Description = "P.", Bindings = ExecuteBinding("/p") },
                new ProcessStepResponse { Name = "QStep", Description = "Q.", Bindings = ExecuteBinding("/q") },
                new ProcessStepResponse { Name = "RStep", Description = "R.", Bindings = ExecuteBinding("/r") }
            ]
        };

        var catalog = sut.Build(new KaleidoRegistry { Processes = [processor] });

        Assert.Equal(
            [hashedP, Hashed("y", "clinic|step|QStep"), Hashed(hashedP, "clinic|step|RStep#1")],
            catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step).Select(x => x.Definition.Name));
    }

    // An information step is never a tool, so it never makes a step's name collide.
    [Fact]
    public void Build_AnInformationStep_DoesNotCountAsACollision()
    {
        var sut = CreateSut((service, type) => new ToolName(type is "StartVisitStep" or "VisitQuestionsStep" ? "clinic_start" : $"{service}_{type}".ToLowerInvariant(), false));

        var catalog = sut.Build(new KaleidoRegistry { Processes = [Visits()] });

        Assert.Contains(catalog.Tools, x => x.Definition.Name == "clinic_start");
        Assert.Empty(catalog.NameCollisions);
    }

    [Fact]
    public void Build_APartialRegistry_IsMarked_WithTheServicesThatFailed()
    {
        var catalog = Build(new KaleidoRegistry
        {
            IsPartial = true,
            Errors = [new RegistryReadError { Source = "radiology", Reason = "timeout" }]
        });

        Assert.True(catalog.IsPartial);
        Assert.Equal(["radiology"], catalog.UnavailableServices);
    }

    [Fact]
    public void FindStep_MapsANameAndPinnedVersionBackToItsCallerVisibleTool()
    {
        var catalog = Build(new KaleidoRegistry { Processes = [Visits() with { ServiceVersion = "1" }] });

        Assert.Equal("clinic_closevisitstep", catalog.FindStep("clinic", "CloseVisitStep", "1")?.Definition.Name);
        Assert.Null(catalog.FindStep("clinic", "CloseVisitStep", "2"));
        Assert.Equal("CloseVisitStep", catalog.FindStepMetadata("clinic", "closevisitstep", "1")?.Name);
    }

    // ── Lookups ──────────────────────────────────────────────────────────────

    private static ProcessRegistryItem Referrals(string viewName = "PatientCardViewSource") => new()
    {
        ServiceName = "referrals",
        Name = "referrals",
        Steps =
        [
            new ProcessStepResponse
            {
                Name = "ReferPatientStep",
                Description = "Refers a patient",
                IsInitial = true,
                Bindings = ExecuteBinding("/referrals/processes/steps/ReferPatientStep"),
                Fields =
                [
                    new ProcessFieldMetadata
                    {
                        Name = "PatientId",
                        Description = "The patient.",
                        DataType = Text,
                        Lookup = new ProcessFieldLookup { ServiceName = "clinic", ServiceVersion = "1", Source = "PatientSource", View = viewName, Field = "Id", Group = "patient", Display = ["Name", "DateOfBirth"] }
                    },
                    new ProcessFieldMetadata
                    {
                        Name = "PatientName",
                        Description = "The patient's name.",
                        DataType = Text,
                        Lookup = new ProcessFieldLookup { ServiceName = "clinic", ServiceVersion = "1", Source = "PatientSource", View = viewName, Field = "Name", Group = "patient" }
                    },
                    new ProcessFieldMetadata { Name = "Reason", Description = "Why.", DataType = Text }
                ]
            }
        ]
    };

    // ── Front door ───────────────────────────────────────────────────────────

    private static ToolCatalog FrontDoor(params string[] listedTools) =>
        CreateSut(listing: McpToolListing.FrontDoor, listedTools: listedTools)
            .Build(new KaleidoRegistry { Queryables = [Patients()], Processes = [Visits(), Referrals()] });

    private static string[] Listed(ToolCatalog catalog) =>
        [.. catalog.Tools.Where(x => x.Listed).Select(x => x.Definition.Name)];

    [Fact]
    public void All_ListsEveryTool_WithoutTheFrontDoorBuiltIns()
    {
        var catalog = Build(new KaleidoRegistry { Queryables = [Patients()], Processes = [Visits()] });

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
        var tool = Tool(Build(new KaleidoRegistry { Queryables = [Patients()], Processes = [Referrals()] }), "referrals_referpatientstep");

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
        var catalog = Build(new KaleidoRegistry { Processes = [Referrals()] });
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
        var catalog = Build(new KaleidoRegistry
        {
            Processes = [new ProcessRegistryItem { ServiceName = "clinic", Name = "clinic", Steps = null }]
        });

        Assert.Empty(catalog.Tools);
        Assert.Empty(catalog.ProcessServices);
    }

    [Fact]
    public void QueryTool_OfAnUndescribedSource_FallsBackToItsName_AndIsReported()
    {
        var bare = new QueryableRegistryItem
        {
            ServiceName = "clinic",
            Name = "PatientSource",
            Bindings = QueryBinding("/clinic/queryable/patients/query"),
            Fields = [new QueryableRegistryField { Name = "Name", Description = "The name.", DataType = Text, IsSearchable = true }],
            Views = [new QueryableRegistryViewItem { Name = "PatientCardViewSource", Bindings = QueryBinding("/clinic/queryable/patients/views/card/query") }]
        };

        var catalog = Build(new KaleidoRegistry { Queryables = [bare] });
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
                new QueryableRegistryField
                {
                    Name = "Kind",
                    DataType = new DataTypeMetadata("string", EnumValues: [new EnumValueMetadata(0, "Outpatient", null), new EnumValueMetadata(1, "Inpatient", null)]),
                    IsFilterable = true,
                    FilterOperators = ["equals"]
                },
                new QueryableRegistryField { Name = "Born", Description = "Date of birth.", DataType = new DataTypeMetadata("string", "date"), IsFilterable = true, FilterOperators = ["between"] },
                new QueryableRegistryField { Name = "Ignored", DataType = Text, IsFilterable = true, FilterOperators = [] }
            ]
        };

        var filters = Tool(Build(new KaleidoRegistry { Queryables = [patients] }), "clinic_patientsource")
            .Definition.InputSchema.GetProperty("properties").GetProperty("filters");

        Assert.Equal("Conditions, all of which must match. Fields and their operators: Kind (outpatient|inpatient): equals; Born (date, Date of birth): between. Pass values typed like the field (in/between take several values; isNull/isTrue take none).", filters.GetProperty("description").GetString());
        Assert.Equal(["Kind", "Born"], filters.GetProperty("items").GetProperty("properties").GetProperty("field").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void QueryTool_ListsAtMostFifteenReturnedFields()
    {
        var patients = Patients() with
        {
            OutputFields = [.. Enumerable.Range(1, 16).Select(i => new QueryableRegistryOutputField { Name = $"F{i}", DataType = Text })]
        };

        var description = Tool(Build(new KaleidoRegistry { Queryables = [patients] }), "clinic_patientsource").Definition.Description;

        Assert.Contains($"Returns: {string.Join(", ", Enumerable.Range(1, 15).Select(i => $"F{i}"))}, ….", description, StringComparison.Ordinal);
        Assert.DoesNotContain("F16", description, StringComparison.Ordinal);
    }

    [Fact]
    public void QueryTool_WhoseSourceDeclaresAnOptionalUndescribedProcessId_TakesItWithoutProcesses()
    {
        var scoped = Patients() with
        {
            Parameters = [new QueryableRegistryParameter { Name = "processId", DataType = Text }]
        };

        var tool = Tool(Build(new KaleidoRegistry { Queryables = [scoped] }), "clinic_patientsource");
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
                new QueryableRegistryViewItem
                {
                    Name = "PatientCardViewSource",
                    Description = "A card.",
                    Bindings = QueryBinding("/clinic/queryable/patients/views/card/query"),
                    Parameters = [new QueryableRegistryParameter { Name = "Since", Description = "From this date.", DataType = Text }]
                }
            ]
        };

        var schema = Tool(Build(new KaleidoRegistry { Queryables = [patients] }), "clinic_patientcardviewsource").Definition.InputSchema;

        Assert.False(schema.TryGetProperty("required", out _));
        Assert.False(schema.GetProperty("properties").GetProperty("parameters").TryGetProperty("required", out _));
        Assert.Equal("From this date.", schema.GetProperty("properties").GetProperty("parameters").GetProperty("properties").GetProperty("since").GetProperty("description").GetString());
    }

    [Fact]
    public void StepTool_OfAnUndescribedStep_FallsBackToItsName_IsReported_AndListsWhatClosesIt()
    {
        var processor = new ProcessRegistryItem
        {
            ServiceName = "clinic",
            Name = "clinic",
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "WaitStep",
                    Bindings = ExecuteBinding("/clinic/processes/steps/WaitStep"),
                    AvailableUntil = [new ProcessStepSummary { Name = "CloseVisitStep" }, new ProcessStepSummary { Name = "CancelVisitStep" }]
                }
            ]
        };

        var catalog = Build(new KaleidoRegistry { Processes = [processor] });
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
                new ProcessStepResponse { Name = "AStep", Description = "A.", Bindings = ExecuteBinding("/a") },
                new ProcessStepResponse { Name = "BStep", Description = "B.", Bindings = ExecuteBinding("/b") },
                new ProcessStepResponse { Name = "CStep", Description = "C.", Bindings = ExecuteBinding("/c") },
                new ProcessStepResponse { Name = "DStep", Description = "D.", Bindings = ExecuteBinding("/d") }
            ]
        };

        var catalog = CreateSut((_, _) => new ToolName("same", false)).Build(new KaleidoRegistry { Processes = [processor] });

        string[] steps = ["AStep", "BStep", "CStep", "DStep"];
        Assert.Equal(
            steps.Select(x => Hashed("same", $"clinic|step|{x}")),
            catalog.Tools.Where(x => x.Kind == KaleidoToolKind.Step).Select(x => x.Definition.Name));
        Assert.Equal(
            steps.Select(x => $"clinic/{x} -> {Hashed("same", $"clinic|step|{x}")} (derives same, shared with another capability)"),
            catalog.NameCollisions);
    }

    [Fact]
    public void Build_ACollisionAtTheLengthLimit_KeepsTheNameWithinIt()
    {
        var longName = new string('x', ToolNameBuilder.MaxLength);

        var catalog = CreateSut((_, _) => new ToolName(longName, false)).Build(new KaleidoRegistry { Queryables = [Patients()] });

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
        var appointments = new QueryableRegistryItem { ServiceName = "clinic", Name = "AppointmentSource", Description = "Appointments.", Bindings = QueryBinding("/clinic/queryable/appointments/query") };
        var billingPatients = Patients() with { ServiceName = "billing", Bindings = QueryBinding("/billing/queryable/patients/query"), Views = [] };
        var alpha = new ProcessRegistryItem
        {
            ServiceName = "alpha",
            Name = "alpha",
            Steps = [new ProcessStepResponse { Name = "PingStep", Description = "Pings.", IsInitial = true, Bindings = ExecuteBinding("/alpha/processes/steps/PingStep") }]
        };
        var referrals = new ProcessRegistryItem
        {
            ServiceName = "referrals",
            Name = "referrals",
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "ReferPatientStep",
                    Description = "Refers a patient",
                    Bindings = ExecuteBinding("/referrals/processes/steps/ReferPatientStep"),
                    Fields =
                    [
                        new ProcessFieldMetadata
                        {
                            Name = "PatientId",
                            Description = "The patient.",
                            DataType = Text,
                            Lookup = new ProcessFieldLookup { ServiceName = "clinic", ServiceVersion = "1", Source = "PatientSource", Field = "Id", Group = "patient" }
                        }
                    ]
                }
            ]
        };

        var tool = Tool(
            Build(new KaleidoRegistry { Queryables = [appointments, billingPatients, Patients()], Processes = [alpha, referrals] }),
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
        var older = Patients() with { ServiceVersion = "0" };
        var current = Patients();
        var catalog = Build(new KaleidoRegistry { Queryables = [older, current], Processes = [Referrals("PatientCardViewSource")] });
        var lookup = Assert.Single(Tool(catalog, "referrals_referpatientstep").Lookups);

        Assert.Equal("1", lookup.ServiceVersion);
        Assert.NotNull(lookup.QueryTool);
        Assert.Equal("1", Tool(catalog, lookup.QueryTool).ServiceVersion);
    }

    [Fact]
    public void StepTool_ALookupOfASourceTheCallerCannotSearch_NamesTheSource()
    {
        var referrals = Referrals() with
        {
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "ReferPatientStep",
                    Description = "Refers a patient",
                    IsInitial = true,
                    Bindings = ExecuteBinding("/referrals/processes/steps/ReferPatientStep"),
                    Fields =
                    [
                        new ProcessFieldMetadata
                        {
                            Name = "PatientId",
                            DataType = Text,
                            Lookup = new ProcessFieldLookup { ServiceName = "clinic", ServiceVersion = "1", Source = "PatientSource", Field = "Id", Group = "patient" }
                        }
                    ]
                }
            ]
        };

        var catalog = Build(new KaleidoRegistry { Processes = [Visits(), referrals] });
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
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "ReferPatientStep",
                    Description = "Refers a patient",
                    IsInitial = true,
                    Bindings = ExecuteBinding("/referrals/processes/steps/ReferPatientStep"),
                    Fields =
                    [
                        new ProcessFieldMetadata
                        {
                            Name = "PatientId",
                            Description = "The patient.",
                            DataType = Text,
                            Notice = new KaleidoNotice("pro_not_permitted", "You do not have access to the query that fills this input."),
                        }
                    ]
                }
            ]
        };

        var tool = Tool(Build(new KaleidoRegistry { Processes = [Visits(), referrals] }), "referrals_referpatientstep");

        Assert.Empty(tool.Lookups);
        Assert.Equal(
            "The patient. Value: comes from a search the user does not have access to (pro_not_permitted). Tell the user; never guess or invent it.",
            ArgumentDescription(tool, "patientId"));
    }

    [Fact]
    public void StepTool_ALookupThroughAViewTheCallerCannotSearch_NamesTheView()
    {
        var tool = Tool(Build(new KaleidoRegistry { Processes = [Referrals()] }), "referrals_referpatientstep");

        Assert.Contains(" patientId and patientName come from PatientCardViewSource on clinic version 1, which you cannot search: ask the user.", tool.Definition.Description, StringComparison.Ordinal);
        Assert.StartsWith("The patient. Value: a PatientCardViewSource result's Id on clinic version 1", ArgumentDescription(tool, "patientId"), StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_MarkClassifiedReturnedStepFields_AndDescribedClassifiedParameters()
    {
        string[] pii = ["Clinic:PII", "PHI"];
        var visits = Visits() with
        {
            Steps =
            [
                new ProcessStepResponse
                {
                    Name = "StartVisitStep",
                    Description = "Opens a visit.",
                    IsInitial = true,
                    Bindings = ExecuteBinding("/clinic/processes/steps/StartVisitStep"),
                    Fields = [new ProcessFieldMetadata { Name = "Phone", DataType = Text, Classifications = pii }],
                    Result = new ProcessStepResultMetadata { OutputFields = [new ProcessOutputFieldMetadata { Name = "VisitId", DataType = Text }, new ProcessOutputFieldMetadata { Name = "Phone", DataType = Text, Classifications = pii }] }
                }
            ]
        };
        var patients = Patients() with
        {
            Parameters = [new QueryableRegistryParameter { Name = "Ssn", Description = " The SSN. ", DataType = Text, Classifications = pii }]
        };

        var catalog = Build(new KaleidoRegistry { Queryables = [patients], Processes = [visits] });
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
            Steps = [new ProcessStepResponse { Name = "NoteStep", Description = "Adds a note.", IsInitial = true, Bindings = ExecuteBinding("/clinic/processes/steps/NoteStep"), Fields = [new ProcessFieldMetadata { Name = "Note", DataType = Text }] }]
        };

        var tool = Tool(Build(new KaleidoRegistry { Processes = [visits] }), "clinic_notestep");

        Assert.False(tool.Definition.InputSchema.GetProperty("properties").GetProperty("note").TryGetProperty("description", out _));
        Assert.False(tool.Definition.InputSchema.TryGetProperty("required", out _));
    }

    [Fact]
    public void StepTool_ALookupThatIsNotListedAtTheFrontDoor_StaysUnlisted_WhenUnresolved()
    {
        var catalog = CreateSut(listing: McpToolListing.FrontDoor).Build(new KaleidoRegistry { Processes = [Referrals()] });

        Assert.True(Tool(catalog, "referrals_referpatientstep").Listed);
        Assert.Empty(catalog.UnknownListedTools);
        Assert.Equal(2, catalog.UnresolvedLookups.Count);
    }

    [Fact]
    public void StepTool_ALookupOfAnUnknownView_IsUnresolved()
    {
        var catalog = Build(new KaleidoRegistry { Queryables = [Patients()], Processes = [Referrals("NoSuchView")] });

        Assert.Equal(2, catalog.UnresolvedLookups.Count);
    }
}

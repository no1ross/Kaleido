using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Registry;
using Kaleido.UnitTests;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Registry.UnitTests;

public sealed class ProcessV1RegistryContributorTests : SutFixture
{
    private static ProcessV1RegistryContributor CreateSut(
        IProcessorStepRegistry steps,
        IRegistryV1ValueProjector projector,
        ILogger<ProcessV1RegistryContributor>? logger = null,
        KaleidoProcessOptions? options = null) =>
        new(steps, new KaleidoServiceOptions { ServiceName = "intake", ServiceVersion = "1", Description = "Intake" },
            options ?? new KaleidoProcessOptions { IsEntryProcessor = true }, projector,
            logger ?? Mock.Of<ILogger<ProcessV1RegistryContributor>>());

    [Fact]
    public void Processes_ProjectsNamedStepsOnceWithTypedInputsAccessAndLookup()
    {
        var step = new ProcessStepRegistration(
            typeof(RegistrationStep), typeof(RegistrationResult), typeof(object));
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([step]);
        var projector = new Mock<IRegistryV1ValueProjector>();
        projector.Setup(x => x.Describe(It.IsAny<PropertyInfo>())).Returns((PropertyInfo property) => new ValueDefinition
        {
            Id = RegistryV1ValueProjector.Name(property.Name),
            Presence = new PresenceDefinition { Required = true, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        });
        projector.Setup(x => x.DescribeType(typeof(RegistrationResult), "result")).Returns(new ValueDefinition
        {
            Id = "result",
            Presence = new PresenceDefinition { Required = false, Nullable = true },
            Schema = new ValueSchema
            {
                Type = "object",
                Properties = new Dictionary<string, ValueDefinition>
                {
                    ["memberName"] = new ValueDefinition
                    {
                        Id = "memberName",
                        Presence = new PresenceDefinition { Required = true, Nullable = false },
                        Schema = new ValueSchema { Type = "string" },
                    },
                },
            },
        });

        var contributor = CreateSut(steps.Object, projector.Object);
        var published = Assert.Single(contributor.Processes());

        Assert.Equal("intake", published.Id);
        Assert.Same(published, contributor.Process());
        Assert.Same(published, Assert.Single(contributor.Processes()));
        Assert.Equal("Intake", published.Description);
        Assert.True(published.EntryPoint);
        Assert.Equal([nameof(RegistrationStep)], published.InitialSteps);
        var detail = Assert.Single(published.Steps);
        Assert.Equal(nameof(RegistrationStep), detail.Id);
        Assert.Same(detail, contributor.Step(typeof(RegistrationStep)));
        Assert.Same(detail, contributor.Find(nameof(RegistrationStep)));
        Assert.Equal("Register", detail.DisplayName);
        Assert.Equal("operation", detail.Behavior.Purpose);
        Assert.True(detail.Behavior.Repeatable);
        var access = Assert.IsType<AccessDefinition>(detail.Access);
        Assert.Equal("restricted", access.Mode);
        Assert.Equal(["registrant"], Assert.Single(access.Requirements, x => x.Type == "role").Values);
        Assert.Equal(["intake-policy"], Assert.Single(access.Requirements, x => x.Type == "policy-reference").Values);
        var lookup = Assert.Single(detail.Inputs, x => x.Id == "memberId").ValueSource?.Lookup;
        Assert.Equal("memberId", lookup?.ValueField);
        Assert.Equal(["name"], lookup?.DisplayFields);
        Assert.Equal("member-group", lookup?.Group);
        Assert.Contains("memberName", Assert.IsAssignableFrom<IReadOnlyDictionary<string, ValueDefinition>>(detail.Result?.Schema.Properties).Keys);
        projector.Verify(x => x.Describe(It.IsAny<PropertyInfo>()), Times.Once);
    }

    [Fact]
    public void Processes_LookupGroupCombinesDisplayFieldsForAllInputs()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(GroupedLookupStep))]);
        var projector = new Mock<IRegistryV1ValueProjector>();
        projector.Setup(x => x.Describe(It.IsAny<PropertyInfo>())).Returns((PropertyInfo property) => new ValueDefinition
        {
            Id = RegistryV1ValueProjector.Name(property.Name),
            Presence = new PresenceDefinition { Required = true, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        });

        var published = Assert.Single(CreateSut(steps.Object, projector.Object).Process().Steps);

        Assert.Equal(2, published.Inputs.Count);
        Assert.All(published.Inputs, input =>
        {
            Assert.Equal("member@1:MemberSource:Search", input.ValueSource?.Lookup?.Group);
            Assert.Equal(["name", "region"], input.ValueSource?.Lookup?.DisplayFields);
        });
    }

    [Fact]
    public void Processes_LookupGroupWithDifferentServiceVersionsFailsStartup()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(InvalidLookupGroupStep))]);

        var error = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(steps.Object, Mock.Of<IRegistryV1ValueProjector>()));

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains("one service version", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Processes_UsesDirectStepAttributesWithoutDuplicatingMetadata()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(RegistrationStep))]);
        var projector = Projector();

        var detail = Assert.Single(CreateSut(steps.Object, projector.Object).Process().Steps);

        Assert.Equal(nameof(RegistrationStep), detail.Id);
        Assert.Equal("Register", detail.DisplayName);
        Assert.Equal("Registers the member", detail.Description);
        Assert.Single(detail.Inputs);
        Assert.Equal("memberId", detail.Inputs[0].Id);
        Assert.Null(detail.Result);
        projector.Verify(x => x.Describe(It.IsAny<PropertyInfo>()), Times.Once);
    }

    [Theory]
    [InlineData(typeof(PlainStep), "restricted", "default-policy")]
    [InlineData(typeof(RegistrationStep), "restricted", "intake-policy")]
    [InlineData(typeof(AnonymousStep), "anonymous", null)]
    public void Processes_ExplicitAccessOverridesDefaultAndOtherwiseInheritsIt(Type type, string mode, string? policy)
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(type)]);
        var options = new KaleidoProcessOptions
        {
            DefaultAuthorization = new AuthorizationMetadata("default-policy", ["default-role"]),
        };

        var access = Assert.IsType<AccessDefinition>(Assert.Single(CreateSut(steps.Object, Projector().Object,
            options: options).Process().Steps).Access);

        Assert.Equal(mode, access.Mode);
        Assert.Equal(policy is null ? 0 : 1, access.Requirements.Count(x => x.Type == "policy-reference"));
        if (policy is not null)
        {
            var requirement = Assert.Single(access.Requirements, x => x.Type == "policy-reference");
            Assert.Equal("intake", requirement.Namespace);
            Assert.Equal([policy], requirement.Values);
            Assert.Equal("all", requirement.Match);
        }

        Assert.Equal(type == typeof(PlainStep) ? ["default-role"] : type == typeof(RegistrationStep) ? ["registrant"] : [],
            access.Requirements.Where(x => x.Type == "role").SelectMany(x => x.Values));
    }

    [Fact]
    public void Processes_NonEntryProcessorStillPublishesItsInitialSteps()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(PlainStep))]);

        var process = CreateSut(steps.Object, Projector().Object,
            options: new KaleidoProcessOptions { IsEntryProcessor = false }).Process();

        Assert.False(process.EntryPoint);
        Assert.Equal([nameof(PlainStep)], process.InitialSteps);
    }

    [Fact]
    public void Processes_ExcludesInformationAndDependentStepsFromInitialSteps()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([
            Registration(typeof(PlainStep)), Registration(typeof(InformationStep)), Registration(typeof(DependentStep)),
        ]);
        var projector = Projector();

        var process = CreateSut(steps.Object, projector.Object).Process();

        Assert.Equal([nameof(PlainStep)], process.InitialSteps);
        var information = Assert.Single(process.Steps, x => x.Id == nameof(InformationStep));
        Assert.Equal("information", information.Behavior.Purpose);
        Assert.Empty(information.Inputs);
        projector.Verify(x => x.Describe(It.Is<PropertyInfo>(property => property.DeclaringType == typeof(InformationStep))), Times.Never);
        Assert.Equal("operation", Assert.Single(process.Steps, x => x.Id == nameof(DependentStep)).Behavior.Purpose);
    }

    [Fact]
    public void Processes_PublishesBehaviorHintsAndRepeatability()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(FlaggedStep)), Registration(typeof(PlainStep))]);

        var published = CreateSut(steps.Object, Projector().Object).Process().Steps;

        var flagged = Assert.Single(published, x => x.Id == nameof(FlaggedStep)).Behavior;
        Assert.Equal("operation", flagged.Purpose);
        Assert.True(flagged.Repeatable);
        Assert.True(flagged.Destructive);
        Assert.True(flagged.External);
        Assert.True(flagged.RequiresConfirmation);
        var plain = Assert.Single(published, x => x.Id == nameof(PlainStep)).Behavior;
        Assert.False(plain.Repeatable);
        Assert.False(plain.Destructive);
        Assert.False(plain.External);
        Assert.False(plain.RequiresConfirmation);
    }

    [Fact]
    public void Processes_PublishesSortedRelationshipIdsAndExcludesAfterStepFromInitialSteps()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(RelationshipStep))]);

        var process = CreateSut(steps.Object, Projector().Object).Process();

        var availability = Assert.Single(process.Steps).Availability;
        Assert.Equal([nameof(FlaggedStep), nameof(PlainStep)], availability.DependsOn);
        Assert.Equal([nameof(FlaggedStep), nameof(PlainStep)], availability.AvailableAfter);
        Assert.Equal([nameof(FlaggedStep), nameof(PlainStep)], availability.AvailableUntil);
        Assert.Empty(process.InitialSteps);
    }

    [Theory]
    [InlineData(typeof(int), "integer")]
    [InlineData(typeof(string), "string")]
    public void Processes_ProjectsScalarResultThroughProjector(Type resultType, string schemaType)
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([new ProcessStepRegistration(typeof(PlainStep), resultType, typeof(object))]);
        var projector = Projector();
        var result = new ValueDefinition
        {
            Id = "result",
            Presence = new PresenceDefinition { Required = false, Nullable = resultType == typeof(string) },
            Schema = new ValueSchema { Type = schemaType },
        };
        projector.Setup(x => x.DescribeType(resultType, "result")).Returns(result);

        Assert.Same(result, Assert.Single(CreateSut(steps.Object, projector.Object).Process().Steps).Result);
        projector.Verify(x => x.DescribeType(resultType, "result"), Times.Once);
    }

    [Fact]
    public void Processes_PreservesProjectedInputSchemaClassificationAndPrompt()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(PublishedInputStep))]);
        var projector = Projector();
        var projected = new ValueDefinition
        {
            Id = "answer",
            DisplayName = "Answer",
            Description = "Answer description",
            Prompt = "Enter answer",
            Presence = new PresenceDefinition { Required = true, Nullable = false },
            Schema = new ValueSchema { Type = "string", MinLength = 2, MaxLength = 30 },
            Classifications = [new ClassificationDefinition { Namespace = "privacy", Code = "private" }],
        };
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == nameof(PublishedInputStep.Answer))))
            .Returns(projected);

        var input = Assert.Single(Assert.Single(CreateSut(steps.Object, projector.Object).Process().Steps).Inputs);

        Assert.Same(projected, input);
        Assert.Equal("Enter answer", input.Prompt);
        Assert.Equal(2, input.Schema.MinLength);
        Assert.Equal(30, input.Schema.MaxLength);
        Assert.Equal("private", Assert.Single(input.Classifications).Code);
        Assert.Null(input.ValueSource);
    }

    [Fact]
    public void Processes_LookupsKeepExplicitAndImplicitGroupsDistinctAcrossQueriesAndPlainInputs()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(DistinctLookupStep))]);
        var inputs = Assert.Single(CreateSut(steps.Object, Projector().Object).Process().Steps).Inputs;

        Assert.Equal(6, inputs.Count);
        Assert.Equal("chosen", Assert.Single(inputs, x => x.Id == "explicitId").ValueSource?.Lookup?.Group);
        var implicitLookup = Assert.Single(inputs, x => x.Id == "implicitId").ValueSource?.Lookup;
        Assert.Equal("member@1:MemberSource:Search", implicitLookup?.Group);
        Assert.Equal("member", implicitLookup?.Service.Name);
        Assert.Equal("1", implicitLookup?.Service.Version);
        Assert.Equal("MemberSource", implicitLookup?.Queryable);
        Assert.Equal("Search", implicitLookup?.View);
        Assert.Equal("memberId", implicitLookup?.ValueField);
        Assert.Equal(["name"], implicitLookup?.DisplayFields);
        Assert.Equal("member@2:MemberSource:Search", Assert.Single(inputs, x => x.Id == "otherVersion").ValueSource?.Lookup?.Group);
        Assert.Equal("member@1:MemberSource:Detail", Assert.Single(inputs, x => x.Id == "otherView").ValueSource?.Lookup?.Group);
        Assert.Equal("member@1:OtherSource", Assert.Single(inputs, x => x.Id == "otherSource").ValueSource?.Lookup?.Group);
        Assert.Null(Assert.Single(inputs, x => x.Id == "plain").ValueSource);
    }

    [Fact]
    public void Read_BindsNestedArrayAndMapMembersFromPublishedSchema()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(NestedStep))]);
        var projector = Projector();
        var item = new ValueSchema
        {
            Type = "object",
            Properties = new Dictionary<string, ValueDefinition>
            {
                ["label"] = new ValueDefinition { Id = "label", Presence = new PresenceDefinition { Required = false, Nullable = false }, Schema = new ValueSchema { Type = "string" } },
            },
        };
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == nameof(NestedStep.Items))))
            .Returns(new ValueDefinition { Id = "items", Presence = new PresenceDefinition { Required = false, Nullable = false }, Schema = new ValueSchema { Type = "array", Items = item } });
        projector.Setup(x => x.Describe(It.Is<PropertyInfo>(p => p.Name == nameof(NestedStep.ByKey))))
            .Returns(new ValueDefinition
            {
                Id = "byKey",
                Presence = new PresenceDefinition { Required = false, Nullable = false },
                Schema = new ValueSchema { Type = "object", AdditionalProperties = item },
            });
        var sut = CreateSut(steps.Object, projector.Object);
        var nested = new NestedValue { Label = "nested" };
        var container = new NestedStep { Items = [nested], ByKey = new Dictionary<string, NestedValue> { ["a"] = nested } };

        Assert.Same(nested, Assert.Single(Assert.IsType<NestedValue[]>(sut.Read(container, "items").Value)));
        Assert.Same(nested, Assert.IsType<Dictionary<string, NestedValue>>(sut.Read(container, "byKey").Value)["a"]);
        Assert.Equal("nested", sut.Read(nested, "label").Value);
        Assert.True(sut.Read(nested, "label").Supplied);
        Assert.Equal(nameof(NestedValue.Label), sut.Input(typeof(NestedValue), "label").Name);
    }

    [Fact]
    public void FindAndRead_RejectUnknownTypesAndIds()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(PublishedInputStep))]);
        var sut = CreateSut(steps.Object, Projector().Object);

        Assert.Null(sut.Find("missing"));
        Assert.Null(sut.Find(typeof(PlainStep)));
        Assert.Same(sut.Step(typeof(PublishedInputStep)), sut.Find("publishedinputstep"));
        Assert.Equal(FrameworkErrorCodes.MissingRegistration,
            Assert.Throws<KaleidoFrameworkException>(() => sut.Step(typeof(PlainStep))).Code);
        Assert.Equal(FrameworkErrorCodes.TypeMismatch,
            Assert.Throws<KaleidoFrameworkException>(() => sut.Input(typeof(PlainStep), "answer")).Code);
        Assert.Equal(FrameworkErrorCodes.TypeMismatch,
            Assert.Throws<KaleidoFrameworkException>(() => sut.Read(new PublishedInputStep(), "missing")).Code);
    }

    [Fact]
    public void Constructor_RejectsProjectedInputWithoutMatchingClrMember()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([Registration(typeof(PublishedInputStep))]);
        var projector = Projector();
        projector.Setup(x => x.Describe(It.IsAny<PropertyInfo>())).Returns(new ValueDefinition
        {
            Id = "nonexistent",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        });

        var error = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(steps.Object, projector.Object));

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration, error.Code);
        Assert.Contains("needs one CLR member", error.Message, StringComparison.Ordinal);
    }

    private static Mock<IRegistryV1ValueProjector> Projector()
    {
        var projector = new Mock<IRegistryV1ValueProjector>();
        projector.Setup(x => x.Describe(It.IsAny<PropertyInfo>())).Returns((PropertyInfo property) => new ValueDefinition
        {
            Id = RegistryV1ValueProjector.Name(property.Name),
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        });
        return projector;
    }

    private static ProcessStepRegistration Registration(Type type) => new(type, null, typeof(object));

    [Fact]
    public void Constructor_LogsTheBuiltV1RegistryOnce()
    {
        var steps = new Mock<IProcessorStepRegistry>();
        steps.SetupGet(x => x.Registrations).Returns([]);
        var logger = new Mock<ILogger<ProcessV1RegistryContributor>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        _ = CreateSut(steps.Object, Mock.Of<IRegistryV1ValueProjector>(), logger.Object);

        var logged = Assert.Single(logger.Invocations, invocation => invocation.Method.Name == nameof(ILogger.Log));
        Assert.Equal(LogLevel.Information, logged.Arguments[0]);
        Assert.Equal("Process registry built for processor intake with 0 steps (0 initial).", logged.Arguments[2].ToString());
    }

    [ProcessStep(DisplayName = "Register", Description = "Registers the member")]
    [Repeatable]
    [KaleidoAuthorization(Policy = "intake-policy", Roles = "registrant")]
    private sealed record RegistrationStep : IProcessStep
    {
        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", View = "Search", Field = "MemberId", Group = "member-group", Display = ["Name"])]
        public Guid MemberId { get; init; }
    }

    [ProcessStep(DisplayName = "Grouped", Description = "Grouped lookups")]
    private sealed record GroupedLookupStep : IProcessStep
    {
        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", View = "Search", Field = "MemberId", Display = ["Name"])]
        public Guid First { get; init; }

        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", View = "Search", Field = "MemberId", Display = ["Region"])]
        public Guid Second { get; init; }
    }

    [ProcessStep(DisplayName = "Invalid", Description = "Conflicting lookup group")]
    private sealed record InvalidLookupGroupStep : IProcessStep
    {
        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", Field = "MemberId", Group = "same")]
        public Guid First { get; init; }

        [Lookup(ServiceName = "member", ServiceVersion = "2", Source = "MemberSource", Field = "MemberId", Group = "same")]
        public Guid Second { get; init; }
    }

    [ProcessStep(DisplayName = "Plain", Description = "Plain step")]
    private sealed record PlainStep : IProcessStep;

    [ProcessStep(DisplayName = "Anonymous", Description = "Anonymous step")]
    [KaleidoAuthorization(AllowAnonymous = true)]
    private sealed record AnonymousStep : IProcessStep;

    [ProcessStep(DisplayName = "Information", Description = "Answers questions")]
    private sealed record InformationStep : IInformationStep
    {
        public string InformationRequestId { get; init; } = string.Empty;
        public string ExchangeId { get; init; } = string.Empty;
        public IReadOnlyList<InformationResponseItem> Items { get; init; } = [];
    }

    [ProcessStep(DisplayName = "Dependent", Description = "Follows plain")]
    [AvailableAfter<PlainStep>]
    private sealed record DependentStep : IProcessStep;

    [ProcessStep(DisplayName = "Flagged", Description = "Irreversible external step", Destructive = true,
        External = true, RequiresConfirmation = true)]
    [Repeatable]
    private sealed record FlaggedStep : IProcessStep;

    [ProcessStep(DisplayName = "Relationships", Description = "Has relationships")]
    [DependsOn<PlainStep>]
    [DependsOn<FlaggedStep>]
    [AvailableAfter<PlainStep>]
    [AvailableAfter<FlaggedStep>]
    [AvailableUntil<PlainStep>]
    [AvailableUntil<FlaggedStep>]
    private sealed record RelationshipStep : IProcessStep;

    [ProcessStep(DisplayName = "Published input", Description = "Has one input")]
    private sealed record PublishedInputStep : IProcessStep
    {
        public string Answer { get; init; } = string.Empty;
    }

    [ProcessStep(DisplayName = "Distinct lookups", Description = "Separate sources")]
    private sealed record DistinctLookupStep : IProcessStep
    {
        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", View = "Search", Field = "MemberId", Group = "chosen")]
        public Guid ExplicitId { get; init; }

        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", View = "Search", Field = "MemberId", Display = ["Name"])]
        public Guid ImplicitId { get; init; }

        [Lookup(ServiceName = "member", ServiceVersion = "2", Source = "MemberSource", View = "Search", Field = "MemberId")]
        public Guid OtherVersion { get; init; }

        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "MemberSource", View = "Detail", Field = "MemberId")]
        public Guid OtherView { get; init; }

        [Lookup(ServiceName = "member", ServiceVersion = "1", Source = "OtherSource", Field = "MemberId")]
        public Guid OtherSource { get; init; }

        public string Plain { get; init; } = string.Empty;
    }

    [ProcessStep(DisplayName = "Nested", Description = "Nested inputs")]
    private sealed record NestedStep : IProcessStep
    {
        public NestedValue[] Items { get; init; } = [];
        public Dictionary<string, NestedValue> ByKey { get; init; } = [];
    }

    private sealed record NestedValue
    {
        public string Label { get; init; } = string.Empty;
    }

    private sealed record RegistrationResult
    {
        public string MemberName { get; init; } = string.Empty;
    }
}

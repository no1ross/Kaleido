using System.Text;
using Kaleido.Contracts.Registry.V1;
using System.Text.Json;
using Kaleido.Transport.AspNet.Middleware;
using Kaleido.Observability;
using Kaleido.Registry;
using Kaleido.Process.Registry;
using Kaleido.Process.Server.Idempotency;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Hosting.UnitTests;

public sealed class ProcessorEndpointRouteBuilderExtensionsTests
    : SutFixture
{
    private static readonly Guid ProcessId = Guid.Parse("0b6f8a52-3c4d-4e1f-9a7b-5d2c8e1f6a30");

    private readonly Mock<IProcessExecutionService> execution = new();
    private readonly Mock<IProcessStateService> state = new();
    private readonly Dictionary<Type, StepDefinition> published = [];

    [Fact]
    public void MapProcessor_WhenEndpointsIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ProcessorEndpointRouteBuilderExtensions.MapProcessor(null!));
    }

    [Fact]
    public void MapProcessor_WhenTheProcessRuntimeIsNotRegistered_ThrowsAConfigurationError()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(new KaleidoServiceOptions { ServiceName = "test-processor" });
        var endpoints = builder.Build();

        var exception = Assert.Throws<KaleidoConfigurationException>(endpoints.MapProcessor);

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration, exception.Code);
    }

    [Fact]
    public void MapProcessor_WhenIdempotencyStoreIsMissing_FailsAtMappingRatherThanTheFirstRequest()
    {
        var endpoints = CreateEndpoints(registerIdempotency: false);

        var exception = Assert.Throws<KaleidoConfigurationException>(endpoints.MapProcessor);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, exception.Code);
    }

    [Fact]
    public void MapProcessor_ReturnsRouteGroupBuilder_SoConventionsCompose()
    {
        var endpoints =
            CreateEndpoints();

        var group =
            endpoints.MapProcessor();

        Assert.IsType<RouteGroupBuilder>(group);
    }

    [Fact]
    public void MapProcessor_RegistersStateAndStepEndpoints()
    {
        var endpoints =
            CreateEndpoints();

        endpoints.MapProcessor();

        Assert.NotNull(FindEndpoint(endpoints, ProcessEndpointNames.ExecuteEndpointName));
        Assert.NotNull(FindEndpoint(endpoints, ProcessEndpointNames.ProcessEndpointName));
        Assert.NotNull(FindEndpoint(endpoints, ProcessEndpointNames.StepExecutionEndpointName("test-step")));
    }

    [Fact]
    public void MapProcessor_UsesExpectedRoutes()
    {
        var endpoints =
            CreateEndpoints(serviceName: "workflows");

        endpoints.MapProcessor();

        Assert.NotEmpty(FindEndpointsByRoute(endpoints, "/processes/execute"));
        Assert.NotEmpty(FindEndpointsByRoute(endpoints, "/processes/{processId}"));
        Assert.Single(FindEndpointsByRoute(endpoints, "/processes/steps/test-step"));
        Assert.Empty(FindEndpointsByRoute(endpoints, "/workflows/1/processes/execute"));
        Assert.Empty(FindEndpointsByRoute(endpoints, "/workflows/1/processes/{processId}"));
        Assert.Empty(FindEndpointsByRoute(endpoints, "/workflows/1/processes/steps/test-step"));
    }

    [Fact]
    public void MapProcessor_UsesDisplayNameTags()
    {
        var endpoints =
            CreateEndpoints();

        endpoints.MapProcessor();

        var executionEndpoint =
            FindEndpoint(
                endpoints,
                ProcessEndpointNames.StepExecutionEndpointName("test-step"))!;

        var executionTags =
            executionEndpoint.Metadata.GetMetadata<ITagsMetadata>();

        Assert.Contains("Test Step", executionTags!.Tags);
    }

    [Fact]
    public void MapProcessor_ExecuteAndStateKeepTheirEndpointDescriptions()
    {
        var endpoints = CreateEndpoints();
        endpoints.MapProcessor();

        var execute = Assert.IsType<RouteEndpoint>(FindEndpoint(endpoints, ProcessEndpointNames.ExecuteEndpointName));
        var state = Assert.IsType<RouteEndpoint>(FindEndpoint(endpoints, ProcessEndpointNames.ProcessEndpointName));
        Assert.Equal("Execute one or more process steps.", execute.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary);
        Assert.Contains("submit all information", execute.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Processes", Assert.IsAssignableFrom<ITagsMetadata>(execute.Metadata.GetMetadata<ITagsMetadata>()).Tags);
        Assert.Equal("Get processor process state.", state.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary);
        Assert.Contains("does not execute any process step", state.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Processes", Assert.IsAssignableFrom<ITagsMetadata>(state.Metadata.GetMetadata<ITagsMetadata>()).Tags);
        Assert.Contains(execute.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), x => x.Type == typeof(ProcessResult));
        Assert.Contains(state.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), x => x.Type == typeof(ProcessStateSnapshot));
    }

    [Fact]
    public void MapProcessor_LogsTheMappedEndpointsOnceAtInformation()
    {
        var logger = new Mock<ILogger>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var endpoints = CreateEndpoints(serviceName: "workflows", startupLogger: logger);

        endpoints.MapProcessor();

        var log = Assert.Single(logger.Invocations, x => string.Equals(x.Method.Name, nameof(ILogger.Log), StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, log.Arguments[0]);
        Assert.Equal(
            "Process endpoints mapped at route prefix /processes with 1 process steps and 1 initial steps.",
            log.Arguments[2]?.ToString());
    }

    [Fact]
    public void MapProcessor_LogsV1InitialStepsRatherThanRegistrationCount()
    {
        var logger = new Mock<ILogger>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var endpoints = CreateEndpoints(startupLogger: logger, initialSteps: []);

        endpoints.MapProcessor();

        var log = Assert.Single(logger.Invocations, x => x.Method.Name == nameof(ILogger.Log));
        Assert.Equal("Process endpoints mapped at route prefix /processes with 1 process steps and 0 initial steps.",
            log.Arguments[2]?.ToString());
    }

    [Fact]
    public void MapProcessor_ZeroTrust_MapsOnlyStepsWithAnExplicitRule()
    {
        var endpoints = CreateEndpoints(
            mode: KaleidoAuthorizationMode.ZeroTrust,
            registrations:
            [
                CreateRegistration(typeof(TestStep), typeof(TestResponse), "Test-Step", new AuthorizationMetadata(null, ["clerk"])),
                CreateRegistration(typeof(UntypedStep), null, "Untyped-Step", AuthorizationMetadata.Unspecified),
            ]);

        endpoints.MapProcessor();

        Assert.NotNull(FindEndpoint(endpoints, ProcessEndpointNames.StepExecutionEndpointName("test-step")));
        Assert.Null(FindEndpoint(endpoints, ProcessEndpointNames.StepExecutionEndpointName("untyped-step")));
    }

    [Theory]
    [InlineData("authenticated")]
    [InlineData("unexpected")]
    public void MapProcessor_RejectsUnsupportedV1Access(string mode)
    {
        var endpoints = CreateEndpoints(stepAccess: new AccessDefinition { Mode = mode });

        var exception = Assert.Throws<KaleidoConfigurationException>(endpoints.MapProcessor);

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration, exception.Code);
    }

    [Fact]
    public void MapProcessor_RejectsUnsupportedV1Requirement()
    {
        var endpoints = CreateEndpoints(stepAccess: new AccessDefinition
        {
            Mode = "restricted",
            Requirements = [new AccessRequirement { Type = "role", Match = "all", Values = ["clerk"] }],
        });

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration,
            Assert.Throws<KaleidoConfigurationException>(endpoints.MapProcessor).Code);
    }

    [Fact]
    public void ToAuthorization_WithRoleAndLocalPolicy_PreservesBothRequirements()
    {
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements =
            [
                new AccessRequirement { Type = "role", Match = "any", Values = ["clerk", "reviewer"] },
                new AccessRequirement
                {
                    Type = "policy-reference",
                    Namespace = "test-processor",
                    Match = "all",
                    Values = ["can-approve"],
                },
            ],
        };

        var authorization = access.ToAuthorization("test-processor");

        Assert.Equal("can-approve", authorization.Policy);
        Assert.Equal(["clerk", "reviewer"], authorization.Roles);
    }

    [Theory]
    [InlineData("other-service", "all", new string[] { "can-approve" })]
    [InlineData("test-processor", "any", new string[] { "can-approve" })]
    [InlineData("test-processor", "all", new string[] { })]
    [InlineData("test-processor", "all", new string[] { "can-approve", "can-reject" })]
    [InlineData("test-processor", "all", new string[] { " " })]
    public void ToAuthorization_WithInvalidPolicyReference_FailsClosed(
        string policyNamespace, string match, string[] values)
    {
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements =
            [
                new AccessRequirement
                {
                    Type = "policy-reference",
                    Namespace = policyNamespace,
                    Match = match,
                    Values = values,
                },
            ],
        };

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration,
            Assert.Throws<KaleidoConfigurationException>(() => access.ToAuthorization("test-processor")).Code);
    }

    [Fact]
    public void ToAuthorization_WithDuplicatePolicyReferences_FailsClosed()
    {
        var policy = new AccessRequirement
        {
            Type = "policy-reference",
            Namespace = "test-processor",
            Match = "all",
            Values = ["can-approve"],
        };
        var access = new AccessDefinition { Mode = "restricted", Requirements = [policy, policy] };

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration,
            Assert.Throws<KaleidoConfigurationException>(() => access.ToAuthorization("test-processor")).Code);
    }

    [Fact]
    public void MapProcessor_AStepWithoutAResultType_IsMappedAsAnUntypedStep()
    {
        var endpoints = CreateEndpoints(
            registrations: [CreateRegistration(typeof(UntypedStep), null, "Untyped-Step", AuthorizationMetadata.Unspecified)]);

        endpoints.MapProcessor();

        var endpoint = FindEndpoint(endpoints, ProcessEndpointNames.StepExecutionEndpointName("untyped-step"));
        Assert.NotNull(endpoint);
        Assert.Single(FindEndpointsByRoute(endpoints, "/processes/steps/untyped-step"));
        var produces = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>();
        Assert.Contains(produces, x => x.Type == typeof(ProcessResult));
        Assert.Contains("Untyped Step", endpoint.Metadata.GetMetadata<ITagsMetadata>()!.Tags);
    }

    [Fact]
    public void MapProcessor_TypedAndUntypedSteps_ShareEndpointMetadata()
    {
        var endpoints = CreateEndpoints(registrations:
        [
            CreateRegistration(typeof(TestStep), typeof(TestResponse), "Test-Step", AuthorizationMetadata.Unspecified),
            CreateRegistration(typeof(UntypedStep), null, "Untyped-Step", AuthorizationMetadata.Unspecified),
        ]);
        endpoints.MapProcessor();

        var typed = FindEndpoint(endpoints, ProcessEndpointNames.StepExecutionEndpointName("test-step"))!;
        var untyped = FindEndpoint(endpoints, ProcessEndpointNames.StepExecutionEndpointName("untyped-step"))!;
        var typedDescription = typed.Metadata.GetMetadata<IEndpointDescriptionMetadata>()!.Description;
        var untypedDescription = untyped.Metadata.GetMetadata<IEndpointDescriptionMetadata>()!.Description;

        Assert.Equal("Execute Test Step.", typed.Metadata.GetMetadata<IEndpointSummaryMetadata>()!.Summary);
        Assert.Equal("Execute Untyped Step.", untyped.Metadata.GetMetadata<IEndpointSummaryMetadata>()!.Summary);
        Assert.Equal(typedDescription.Replace("Test Step", "Untyped Step", StringComparison.Ordinal), untypedDescription);
        Assert.Equal(typeof(ExecuteStepRequest<TestStep>), typed.Metadata.GetMetadata<IAcceptsMetadata>()!.RequestType);
        Assert.Equal(typeof(ExecuteStepRequest<UntypedStep>), untyped.Metadata.GetMetadata<IAcceptsMetadata>()!.RequestType);
        Assert.Contains("application/json", typed.Metadata.GetMetadata<IAcceptsMetadata>()!.ContentTypes);
        Assert.Contains("application/json", untyped.Metadata.GetMetadata<IAcceptsMetadata>()!.ContentTypes);
        Assert.Contains(typed.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), x => x.Type == typeof(ProcessResult));
        Assert.Contains(untyped.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(), x => x.Type == typeof(ProcessResult));
    }

    [Theory]
    [InlineData(KaleidoAuthorizationMode.Authenticated)]
    [InlineData(KaleidoAuthorizationMode.ZeroTrust)]
    public void MapProcessor_WhenEnforcing_AndNoStepAllowsAnonymous_ExecuteAndStateRequireACaller(
        KaleidoAuthorizationMode mode)
    {
        var endpoints =
            CreateEndpoints(
                mode: mode,
                stepAuthorization: new AuthorizationMetadata(null, ["clerk"]));

        endpoints.MapProcessor();

        Assert.NotEmpty(AuthorizeData(endpoints, ProcessEndpointNames.ExecuteEndpointName));
        Assert.NotEmpty(AuthorizeData(endpoints, ProcessEndpointNames.ProcessEndpointName));
    }

    [Fact]
    public void MapProcessor_WhenAStepAllowsAnonymous_ExecuteAndStateStayOpen()
    {
        var endpoints =
            CreateEndpoints(
                mode: KaleidoAuthorizationMode.ZeroTrust,
                stepAuthorization: AuthorizationMetadata.Unspecified with { AllowAnonymous = true });

        endpoints.MapProcessor();

        Assert.Empty(AuthorizeData(endpoints, ProcessEndpointNames.ExecuteEndpointName));
        Assert.Empty(AuthorizeData(endpoints, ProcessEndpointNames.ProcessEndpointName));
    }

    [Fact]
    public void MapProcessor_WhenNotEnforcing_ExecuteAndStateAttachNoAuthorization()
    {
        var endpoints =
            CreateEndpoints(
                mode: KaleidoAuthorizationMode.None);

        endpoints.MapProcessor();

        Assert.Empty(AuthorizeData(endpoints, ProcessEndpointNames.ExecuteEndpointName));
        Assert.Empty(AuthorizeData(endpoints, ProcessEndpointNames.ProcessEndpointName));
    }

    [Fact]
    public async Task ExecuteEndpoint_PassesTheRequestToTheExecutionService_AndAnswersOk()
    {
        execution
            .Setup(x => x.ExecuteAsync(It.IsAny<ExecuteProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult { ProcessId = ProcessId, State = ProcessExecutionState.AwaitingStepSelection });
        var endpoints = CreateEndpoints();
        endpoints.MapProcessor();

        var context = await InvokeAsync(
            endpoints,
            ProcessEndpointNames.ExecuteEndpointName,
            body: """{"steps":[{"stepName":"Test-Step","request":{}}]}""");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(ProcessId, ReadJson(context).GetProperty("processId").GetGuid());
        execution.Verify(
            x => x.ExecuteAsync(
                It.Is<ExecuteProcessRequest>(r => r.Steps.Single().StepName == "Test-Step"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task StateEndpoint_WhenTheProcessExists_AnswersOkWithTheState()
    {
        state
            .Setup(x => x.GetCurrentState(ProcessId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessStateSnapshot { ProcessId = ProcessId, ServiceName = "test-processor" });
        var endpoints = CreateEndpoints();
        endpoints.MapProcessor();

        var context = await InvokeAsync(
            endpoints,
            ProcessEndpointNames.ProcessEndpointName,
            routeValues: new() { ["processId"] = ProcessId.ToString() });

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(ProcessId, ReadJson(context).GetProperty("processId").GetGuid());
    }

    [Fact]
    public async Task StateEndpoint_WhenTheProcessDoesNotExist_AnswersNotFound()
    {
        state
            .Setup(x => x.GetCurrentState(ProcessId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessStateSnapshot?)null);
        var endpoints = CreateEndpoints();
        endpoints.MapProcessor();

        var context = await InvokeAsync(
            endpoints,
            ProcessEndpointNames.ProcessEndpointName,
            routeValues: new() { ["processId"] = ProcessId.ToString() });

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        state.Verify(x => x.GetCurrentState(ProcessId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TypedStepEndpoint_ExecutesTheTypedStep_AndAnswersOk()
    {
        execution
            .Setup(x => x.ExecuteStepAsync(It.IsAny<ExecuteStepRequest<TestStep>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult
            {
                ProcessId = ProcessId,
                State = ProcessExecutionState.AwaitingStepSelection,
                Steps = [new ProcessStepResult
                {
                    StepName = "Test-Step",
                    CandidateStatus = StepCandidateStatus.Built,
                    IncludedInExecutionPlan = true,
                    ExecutionStatus = StepExecutionStatus.Completed,
                    Response = new TestResponse(),
                }],
            });
        var endpoints = CreateEndpoints();
        endpoints.MapProcessor();

        var context = await InvokeAsync(
            endpoints,
            ProcessEndpointNames.StepExecutionEndpointName("test-step"),
            body: """{"processStep":{}}""");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        var json = ReadJson(context);
        Assert.Equal(ProcessId, json.GetProperty("processId").GetGuid());
        Assert.Equal("Test-Step", json.GetProperty("steps")[0].GetProperty("stepName").GetString());
        execution.Verify(
            x => x.ExecuteStepAsync(It.Is<ExecuteStepRequest<TestStep>>(r => r.ProcessStep != null), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UntypedStepEndpoint_ExecutesTheUntypedStep_AndAnswersOk()
    {
        execution
            .Setup(x => x.ExecuteStepAsync(It.IsAny<ExecuteStepRequest<UntypedStep>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult
            {
                ProcessId = ProcessId,
                State = ProcessExecutionState.AwaitingStepSelection,
                Steps = [new ProcessStepResult
                {
                    StepName = "Untyped-Step",
                    CandidateStatus = StepCandidateStatus.Built,
                    IncludedInExecutionPlan = true,
                    ExecutionStatus = StepExecutionStatus.Completed,
                }],
            });
        var endpoints = CreateEndpoints(
            registrations: [CreateRegistration(typeof(UntypedStep), null, "Untyped-Step", AuthorizationMetadata.Unspecified)]);
        endpoints.MapProcessor();

        var context = await InvokeAsync(
            endpoints,
            ProcessEndpointNames.StepExecutionEndpointName("untyped-step"),
            body: """{"processStep":{}}""");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("Untyped-Step", ReadJson(context).GetProperty("steps")[0].GetProperty("stepName").GetString());
        execution.Verify(
            x => x.ExecuteStepAsync(It.IsAny<ExecuteStepRequest<UntypedStep>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UntypedStepEndpoint_WhenTheBodyIsNotJson_AnswersUnsupportedMediaType()
    {
        var handler = new Mock<IKaleidoExceptionHandler>();
        handler
            .Setup(x => x.HandleAsync(It.IsAny<HttpContext>(), It.IsAny<Exception>(), It.IsAny<CancellationToken>()))
            .Callback((HttpContext http, Exception exception, CancellationToken _) =>
                http.Response.StatusCode = ((BadHttpRequestException)exception).StatusCode)
            .Returns(Task.CompletedTask);
        var endpoints = CreateEndpoints(
            registrations: [CreateRegistration(typeof(UntypedStep), null, "Untyped-Step", AuthorizationMetadata.Unspecified)],
            exceptionHandler: handler.Object);
        endpoints.MapProcessor();

        var context = await InvokeAsync(
            endpoints,
            ProcessEndpointNames.StepExecutionEndpointName("untyped-step"),
            body: "plain",
            contentType: "text/plain");

        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, context.Response.StatusCode);
        execution.Verify(
            x => x.ExecuteStepAsync(It.IsAny<ExecuteStepRequest<UntypedStep>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static async Task<DefaultHttpContext> InvokeAsync(
        WebApplication endpoints,
        string endpointName,
        string? body = null,
        string contentType = "application/json",
        RouteValueDictionary? routeValues = null)
    {
        var endpoint = FindEndpoint(endpoints, endpointName)!;
        var scope = endpoints.Services.CreateScope();
        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
        };
        context.Response.Body = new MemoryStream();
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetectionFeature(body is not null));

        if (body is not null)
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.ContentType = contentType;
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        }

        if (routeValues is not null)
        {
            context.Request.RouteValues = routeValues;
        }

        await endpoint.RequestDelegate!(context);
        return context;
    }

    private static JsonElement ReadJson(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        return JsonDocument.Parse(context.Response.Body).RootElement.Clone();
    }

    private static IReadOnlyCollection<Microsoft.AspNetCore.Authorization.IAuthorizeData> AuthorizeData(
        IEndpointRouteBuilder endpoints,
        string name) =>
        FindEndpoint(endpoints, name)!
            .Metadata
            .GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>();

    private static RouteEndpoint? FindEndpoint(
        IEndpointRouteBuilder endpoints,
        string name) =>
        endpoints.DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .SingleOrDefault(x =>
                x.Metadata
                    .OfType<IEndpointNameMetadata>()
                    .Any(m => string.Equals(
                        m.EndpointName,
                        name,
                        StringComparison.Ordinal)));

    private static RouteEndpoint[] FindEndpointsByRoute(
        IEndpointRouteBuilder endpoints,
        string route) =>
        endpoints.DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(x => string.Equals(
                Normalize(x.RoutePattern.RawText),
                Normalize(route),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private static string Normalize(
        string? route) =>
        (route ?? string.Empty)
            .Trim()
            .Trim('/');

    private WebApplication CreateEndpoints(
        string serviceName = "test-processor",
        KaleidoAuthorizationMode mode = KaleidoAuthorizationMode.None,
        AuthorizationMetadata? stepAuthorization = null,
        IReadOnlyCollection<ProcessStepRegistration>? registrations = null,
        Mock<ILogger>? startupLogger = null,
        IKaleidoExceptionHandler? exceptionHandler = null,
        bool registerIdempotency = true,
        AccessDefinition? stepAccess = null,
        IReadOnlyList<string>? initialSteps = null)
    {
        var builder =
            WebApplication.CreateBuilder();

        builder.Services.AddRouting();
        builder.Services.AddSingleton(new KaleidoProcessHttpOptions());
        builder.Services.AddSingleton(new KaleidoHttpServerOptions());
        builder.Services.AddSingleton(new KaleidoServerOptions { AuthorizationMode = mode });
        builder.Services.AddSingleton<IProcessExecutionService>(execution.Object);
        builder.Services.AddSingleton<IProcessStateService>(state.Object);
        var registered = registrations ?? [CreateRegistration(typeof(TestStep), typeof(TestResponse), "Test-Step", stepAuthorization ?? AuthorizationMetadata.Unspecified)];
        builder.Services.AddSingleton<IProcessorStepRegistry>(CreateRegistry(registered));
        var definitions = new Mock<IProcessV1Definitions>();
        var steps = registered.Select(registration => published[registration.StepType] with
        {
            Access = stepAccess ?? published[registration.StepType].Access,
        }).ToArray();
        foreach (var (registration, step) in registered.Zip(steps))
        {
            published[registration.StepType] = step;
        }
        definitions.Setup(x => x.Process()).Returns(new ProcessDefinition
        {
            Id = serviceName,
            Steps = steps,
            InitialSteps = initialSteps ?? [.. steps.Select(step => step.Id)],
        });
        definitions.Setup(x => x.Step(It.IsAny<Type>())).Returns((Type type) => published[type]);
        builder.Services.AddSingleton(definitions.Object);
        builder.Services.AddSingleton(new KaleidoServiceOptions { ServiceName = serviceName, ServiceVersion = "1", DisplayName = "Test Processor" });
        if (registerIdempotency)
        {
            builder.Services.AddSingleton(Mock.Of<IProcessIdempotencyStore>());
        }

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(Mock.Of<IKaleidoCorrelationContextAccessor>(x => x.Current == new KaleidoCorrelationContext()));

        if (exceptionHandler is not null)
        {
            builder.Services.AddSingleton(exceptionHandler);
        }

        if (startupLogger is not null)
        {
            var factory = new Mock<ILoggerFactory>();
            factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(startupLogger.Object);
            builder.Services.AddSingleton(factory.Object);
        }

        return builder.Build();
    }

    private ProcessStepRegistration CreateRegistration(
        Type stepType,
        Type? resultType,
        string name,
        AuthorizationMetadata authorization)
    {
        var requirements = new List<AccessRequirement>();
        if (authorization.Roles.Count > 0)
        {
            requirements.Add(new AccessRequirement { Type = "role", Match = "any", Values = authorization.Roles });
        }

        if (authorization.Policy is { } policy)
        {
            requirements.Add(new AccessRequirement
            {
                Type = "policy-reference",
                Namespace = "test-processor",
                Match = "all",
                Values = [policy],
            });
        }

        published[stepType] = new StepDefinition
        {
            Id = name,
            DisplayName = name.Replace('-', ' '),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Availability = new StepAvailabilityDefinition(),
            Access = new AccessDefinition
            {
                Mode = authorization.AllowAnonymous ? "anonymous" : requirements.Count > 0 ? "restricted" : "unspecified",
                Requirements = requirements,
            },
        };
        return new ProcessStepRegistration(stepType, resultType, typeof(TestStepHandler));
    }

    private static IProcessorStepRegistry CreateRegistry(
        IReadOnlyCollection<ProcessStepRegistration> registrations)
    {
        var registry =
            new Mock<IProcessorStepRegistry>();

        registry
            .Setup(x => x.Registrations)
            .Returns(registrations);

        return registry.Object;
    }

    public sealed record TestStep : IProcessStep;

    public sealed record UntypedStep : IProcessStep;

    public sealed record TestResponse;

    public sealed class TestStepHandler : IProcessStepHandler<TestStep, TestResponse>
    {
        public Task<ProcessStepHandlerResult<TestResponse>> ExecuteAsync(
            TestStep step,
            ProcessStepContext context,
            CancellationToken cancellationToken)
        {
            throw new NotImplementedException();
        }
    }

    private sealed class BodyDetectionFeature(bool canHaveBody)
        : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }
}

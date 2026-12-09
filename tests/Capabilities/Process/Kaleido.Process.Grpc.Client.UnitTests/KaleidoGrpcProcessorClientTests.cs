using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;
using ProtoProcess = Kaleido.Process.Grpc.V1.KaleidoProcess;

namespace Kaleido.Process.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcProcessorClientTests : SutFixture
{
    private readonly Mock<IKaleidoRegistryTargetResolver> targets = new();
    private readonly Mock<IKaleidoGrpcCredentialStamper> credentials = new();
    private readonly Mock<IKaleidoGrpcChannelPool> pool = new();
    private readonly Mock<IKaleidoGrpcResilience> resilience = new();
    private readonly Mock<IKaleidoGrpcCorrelation> grpcCorrelation = new();
    private static readonly Uri DirectOrigin = new("https://clinic.internal/");
    private static readonly string Service = ProtoProcess.Descriptor.FullName;

    private KaleidoGrpcProcessorClient CreateSut() => new("clinic", "1", targets.Object,
        new ProcessGrpcChannelFactory(Gateway: null), pool.Object, resilience.Object, credentials.Object,
        Mock.Of<IProcessV1ProtoMapper>(), Mock.Of<IKaleidoCorrelationContextAccessor>(), grpcCorrelation.Object,
        new KaleidoServiceOptions { ServiceName = "consumer", ServiceVersion = "1" });

    [Fact]
    public async Task ExecuteAsync_RejectsAnHttpOnlyProcessBeforeSendingCallerCredentials()
    {
        SetupTarget(processes: [Process(bindings: [new BindingDefinition
        {
            Transport = "http", Operation = "execute",
            Http = new HttpBindingDefinition { Method = "POST", Path = "/processes/execute" },
        }])]);

        await AssertRouteUnavailableAsync(() => CreateSut().ExecuteAsync(Request(), "one-call", TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("http", false)]
    [InlineData("grpc", true)]
    public async Task ExecuteAsync_RejectsAResolvedNonGrpcRouteBeforeCredentials(string transport, bool httpDetails)
    {
        SetupTarget(transport: new TransportRouteDefinition
        {
            Transport = transport,
            Http = httpDetails ? new HttpRouteDefinition { BasePath = "/" } : null,
        });

        await AssertRouteUnavailableAsync(() => CreateSut().ExecuteAsync(Request(), "key", TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong-version")]
    public async Task GetProcessStateAsync_RejectsMissingAmbiguousOrUnpinnedService(string variant)
    {
        var service = PublishedService();
        SetupTarget(services: variant switch
        {
            "missing" => [],
            "duplicate" => [service, service],
            _ => [service],
        }, resolvedVersion: variant == "wrong-version" ? "2" : "1");

        await AssertRouteUnavailableAsync(() => CreateSut().GetProcessStateAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    public async Task ExecuteAsync_RejectsMissingOrAmbiguousProcessor(string variant)
    {
        var process = Process();
        SetupTarget(processes: variant == "missing" ? [] : [process, process]);

        await AssertRouteUnavailableAsync(() => CreateSut().ExecuteAsync(Request(), "key", TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("http-details", false)]
    [InlineData("missing-grpc", false)]
    [InlineData("wrong-service", false)]
    [InlineData("wrong-method", false)]
    [InlineData("missing", true)]
    [InlineData("duplicate", true)]
    [InlineData("http-details", true)]
    [InlineData("missing-grpc", true)]
    [InlineData("wrong-service", true)]
    [InlineData("wrong-method", true)]
    public async Task ProcessOperations_RejectMalformedOrAmbiguousGrpcBindings(string variant, bool state)
    {
        var operation = state ? "state" : "execute";
        var method = state ? "GetState" : "Execute";
        var binding = GrpcBinding(operation, method) with
        {
            Http = variant == "http-details" ? new HttpBindingDefinition { Method = "POST", Path = "/invalid" } : null,
            Grpc = variant switch
            {
                "missing-grpc" => null,
                "wrong-service" => new GrpcBindingDefinition { Service = "wrong.Service", Method = method },
                "wrong-method" => new GrpcBindingDefinition { Service = Service, Method = "Other" },
                _ => new GrpcBindingDefinition { Service = Service, Method = method },
            },
        };
        IReadOnlyList<BindingDefinition> bindings = variant switch
        {
            "missing" => [],
            "duplicate" => [binding, binding],
            _ => [binding],
        };
        SetupTarget(processes: [Process(bindings: bindings)]);

        if (state)
        {
            await AssertRouteUnavailableAsync(() => CreateSut().GetProcessStateAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        }
        else
        {
            await AssertRouteUnavailableAsync(() => CreateSut().ExecuteAsync(Request(), "key", TestContext.Current.CancellationToken));
        }
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong-method")]
    [InlineData("wrong-service")]
    [InlineData("http-details")]
    [InlineData("missing-grpc")]
    public async Task ExecuteAsync_RejectsStepNotPublishedWithOneValidGrpcBinding(string variant)
    {
        var binding = GrpcBinding("execute", "Execute");
        var step = Step(bindings: [variant switch
        {
            "wrong-method" => binding with { Grpc = new GrpcBindingDefinition { Service = Service, Method = "GetState" } },
            "wrong-service" => binding with { Grpc = new GrpcBindingDefinition { Service = "wrong.Service", Method = "Execute" } },
            "http-details" => binding with { Http = new HttpBindingDefinition { Method = "POST", Path = "/invalid" } },
            "missing-grpc" => binding with { Grpc = null },
            _ => binding,
        }]);
        SetupTarget(processes: [Process(steps: variant switch
        {
            "missing" => [],
            "duplicate" => [step, step],
            _ => [step],
        })]);

        await AssertRouteUnavailableAsync(() => CreateSut().ExecuteAsync(Request(("Review", new { Code = "ok" })), "key", TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Fact]
    public async Task ExecuteAsync_RejectsOversizedTypedStepInputBeforeCredentials()
    {
        SetupTarget();
        var error = await Assert.ThrowsAsync<KaleidoValidationException>(() => CreateSut().ExecuteStepAsync(
            "Review", new { Code = new string('x', 65_536) }, null, "key", TestContext.Current.CancellationToken));

        Assert.Equal(ProcessorErrorCodes.InvalidRequest, error.Code);
        VerifyNoOutboundCalls();
    }

    [Fact]
    public async Task GetProcessStateAsync_RejectsCentralRouteWithoutConfiguredGateway()
    {
        SetupTarget(central: true);
        credentials.Setup(x => x.ForCallerAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        grpcCorrelation.Setup(x => x.Stamp(It.IsAny<KaleidoCorrelationContext>(), It.IsAny<string>(), It.IsAny<Guid?>()))
            .Returns([]);

        await AssertRouteUnavailableAsync(() => CreateSut().GetProcessStateAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        pool.VerifyNoOtherCalls();
        resilience.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("control\ncharacter")]
    public async Task ExecuteAsync_RejectsInvalidKeysBeforeResolvingATarget(string key)
    {
        await Assert.ThrowsAsync<KaleidoValidationException>(() => CreateSut().ExecuteAsync(Request(), key,
            TestContext.Current.CancellationToken));
        targets.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_RejectsOverlongKeyBeforeResolvingATarget()
    {
        await Assert.ThrowsAsync<KaleidoValidationException>(() => CreateSut().ExecuteAsync(Request(), new string('x', 201),
            TestContext.Current.CancellationToken));
        targets.VerifyNoOtherCalls();
    }

    private void SetupTarget(IReadOnlyList<ProcessDefinition>? processes = null, IReadOnlyList<ServiceDefinition>? services = null,
        TransportRouteDefinition? transport = null, string resolvedVersion = "1", bool central = false)
    {
        var service = new ServiceReference { Name = "clinic", Version = resolvedVersion };
        var document = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch },
            Diagnostics = new RegistryDiagnostics(),
            Services = services ?? [PublishedService(processes)],
        };
        var target = new KaleidoRegistryTarget(document, new RegistryServiceAvailability
        {
            Service = service,
            Availability = new AvailabilityDefinition { Status = "available" },
        }, transport ?? new TransportRouteDefinition { Transport = "grpc" }, central ? null : DirectOrigin);
        targets.Setup(x => x.ResolveAsync("clinic", "1", It.Is<IReadOnlyCollection<string>>(t => t.Contains("grpc")),
            It.IsAny<CancellationToken>())).ReturnsAsync(target);
    }

    private static ServiceDefinition PublishedService(IReadOnlyList<ProcessDefinition>? processes = null) => new()
    {
        Id = new ServiceReference { Name = "clinic", Version = "1" },
        Availability = new AvailabilityDefinition { Status = "available" },
        Processes = processes ?? [Process()],
    };

    private static ProcessDefinition Process(IReadOnlyList<BindingDefinition>? bindings = null, IReadOnlyList<StepDefinition>? steps = null) => new()
    {
        Id = "clinic",
        Bindings = bindings ?? [GrpcBinding("execute", "Execute"), GrpcBinding("state", "GetState")],
        Steps = steps ?? [Step()],
    };

    private static StepDefinition Step(IReadOnlyList<BindingDefinition>? bindings = null) => new()
    {
        Id = "Review",
        Availability = new StepAvailabilityDefinition(),
        Behavior = new StepBehaviorDefinition { Purpose = "operation" },
        Bindings = bindings ?? [GrpcBinding("execute", "Execute")],
    };

    private static BindingDefinition GrpcBinding(string operation, string method) => new()
    {
        Transport = "grpc",
        Operation = operation,
        Grpc = new GrpcBindingDefinition { Service = Service, Method = method },
    };

    private static ProcessRequest Request(params (string Name, object? Input)[] steps) => new()
    {
        Processor = new ProcessorRequest { Steps = steps.ToDictionary(x => x.Name, x => x.Input) },
    };

    private static async Task AssertRouteUnavailableAsync(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<KaleidoRegistryClientException>(action);
        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, error.Code);
    }

    private void VerifyNoOutboundCalls()
    {
        credentials.VerifyNoOtherCalls();
        pool.VerifyNoOtherCalls();
        resilience.VerifyNoOtherCalls();
    }
}

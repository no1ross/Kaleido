using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Control.Http.Server.UnitTests;

public sealed class HttpRegistryPublicationValidatorTests : SutFixture
{
    private static HttpRegistryPublicationValidator CreateSut() => new();

    private static RegistryRegistration Registration() => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Service = new ServiceReference { Name = "radiology", Version = "2026-11" },
        BuildVersion = "1.0.0-preview.1",
        InstanceId = Guid.NewGuid(),
        Processes = [new ProcessDefinition { Id = "radiology" }],
        Queryables = [new QueryableDefinition { Id = "ScanSource" }],
    };

    private static TransportRouteDefinition Route(string path = "/") => new()
    {
        Transport = "http",
        Http = new HttpRouteDefinition { BasePath = path },
    };

    private static BindingDefinition Http(string operation, string method, string path) => new()
    {
        Transport = "http",
        Operation = operation,
        Http = new HttpBindingDefinition { Method = method, Path = path },
    };

    private static StepDefinition Step(string path) => new()
    {
        Id = "OrderScanStep",
        Availability = new StepAvailabilityDefinition(),
        Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
        Bindings = [Http("execute", "POST", path)],
    };

    private static QueryableViewDefinition View(string path) => new()
    {
        Id = "ScanView",
        Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
        Bindings = [Http("query", "POST", path)],
    };

    [Fact]
    public void DefaultRoute_IsTheServiceLocalHttpRoot()
    {
        Assert.Equal(Route(), CreateSut().DefaultRoute(Registration()));
    }

    [Theory]
    [InlineData("https://other.test/radiology/2026-11")]
    [InlineData("//other.test/radiology/2026-11")]
    [InlineData("/other/2026-11")]
    [InlineData("/radiology/2026-11/extra")]
    [InlineData("/radiology/%2e%2e/2026-11")]
    [InlineData("")]
    public void UnsafeHttpRoot_IsRejected(string route)
    {
        Assert.NotNull(CreateSut().Validate(Registration(), Route(route)));
    }

    [Fact]
    public void MissingHttpRoot_IsRejected()
    {
        Assert.NotNull(CreateSut().Validate(Registration(), new TransportRouteDefinition { Transport = "http" }));
    }

    [Theory]
    [InlineData("step", "https://other.test/radiology/2026-11/processes/steps/scan")]
    [InlineData("source", "//other.test/radiology/2026-11/queryable/scan/query")]
    [InlineData("view", "/other/2026-11/queryable/scan/view/query")]
    [InlineData("state", "/radiology/2026-11/processes/../registry")]
    [InlineData("execute", "/radiology/2026-11/%2e%2e/registry")]
    [InlineData("execute", "/processes/../registry")]
    [InlineData("execute", "/processes/%2e%2e/registry")]
    [InlineData("execute", "/processes//execute")]
    [InlineData("execute", "/processes/execute?other=1")]
    [InlineData("execute", "/processes/execute#fragment")]
    [InlineData("execute", "/processes/execute\\other")]
    [InlineData("execute", "/processes/.")]
    [InlineData("execute", "/processes/execute/")]
    [InlineData("execute", "/processes")]
    [InlineData("execute", "/queryable/scan/query")]
    [InlineData("source", "/queryable/../registry")]
    [InlineData("source", "/processes/execute")]
    [InlineData("initial", "/processes/../registry")]
    [InlineData("dependency", "/processes/../registry")]
    [InlineData("after", "/processes/../registry")]
    [InlineData("until", "/processes/../registry")]
    public void UnsafePublishedCapabilityPath_IsRejected(string kind, string path)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var query = Assert.Single(registration.Queryables);
        var step = Step(path);
        registration = kind switch
        {
            "step" => registration with { Processes = [process with { Steps = [step] }] },
            "initial" => registration with { Processes = [process with { InitialSteps = [step.Id], Steps = [step] }] },
            "dependency" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { DependsOn = ["PriorStep"] } }] }] },
            "after" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { AvailableAfter = ["PriorStep"] } }] }] },
            "until" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { AvailableUntil = ["End"] } }] }] },
            "source" => registration with { Queryables = [query with { Bindings = [Http("query", "POST", path)] }] },
            "view" => registration with { Queryables = [query with { Views = [View(path)] }] },
            "state" => registration with { Processes = [process with { Bindings = [Http("state", "GET", path)] }] },
            _ => registration with { Processes = [process with { Bindings = [Http("execute", "POST", path)] }] },
        };

        Assert.NotNull(CreateSut().Validate(registration, Route()));
    }

    [Fact]
    public void HttpBindingWithGrpcDetails_IsRefused()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with
        {
            Processes = [process with { Bindings = [Http("execute", "POST", "/processes/execute") with
            {
                Grpc = new GrpcBindingDefinition { Service = "kaleido.grpc.v1.KaleidoProcess", Method = "Execute" },
            }] }],
        };
        Assert.NotNull(CreateSut().Validate(registration, Route()));
    }

    [Fact]
    public void SafePublishedPaths_AreAccepted()
    {
        var registration = Registration();
        registration = registration with
        {
            Processes = [Assert.Single(registration.Processes) with { Bindings = [Http("execute", "POST", "/processes/execute")] }],
            Queryables = [Assert.Single(registration.Queryables) with { Bindings = [Http("query", "POST", "/queryable/scansource/query")] }],
        };

        Assert.Null(CreateSut().Validate(registration, Route()));
    }

    [Fact]
    public void SafeNestedPublishedPaths_AreAccepted()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var query = Assert.Single(registration.Queryables);
        registration = registration with
        {
            Processes = [process with
            {
                InitialSteps = ["Start"],
                Steps =
                [
                    Step("/processes/steps/start") with { Id = "Start" },
                    Step("/processes/steps/continue") with
                    {
                        Id = "Continue",
                        Availability = new StepAvailabilityDefinition
                        {
                            DependsOn = ["Start"],
                            AvailableAfter = ["Start"],
                            AvailableUntil = ["End"],
                        },
                    },
                    Step("/processes/steps/end") with { Id = "End" },
                ],
            }],
            Queryables = [query with { Views = [View("/queryable/scansource/scanview/query")] }],
        };

        Assert.Null(CreateSut().Validate(registration, Route()));
    }

    [Fact]
    public void EmptyBindingsAndOtherTransports_AreAccepted()
    {
        var registration = Registration();
        Assert.Null(CreateSut().Validate(registration, Route()));

        var process = Assert.Single(registration.Processes);
        var query = Assert.Single(registration.Queryables);
        var other = new BindingDefinition
        {
            Transport = "grpc",
            Operation = "execute",
            Http = new HttpBindingDefinition { Method = "POST", Path = "https://other.test/elsewhere" },
        };
        registration = registration with
        {
            Processes = [process with { Bindings = [other], Steps = [Step("/processes/steps/start") with { Bindings = [other] }] }],
            Queryables = [query with { Bindings = [other], Views = [View("/queryable/scansource/scanview/query") with { Bindings = [other] }] }],
        };

        Assert.Null(CreateSut().Validate(registration, Route()));
    }

    [Fact]
    public void HttpTransport_IsCaseInsensitive()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with { Processes = [process with { Bindings = [Http("execute", "POST", "/processes/../registry") with { Transport = "HTTP" }] }] };

        Assert.NotNull(CreateSut().Validate(registration, Route()));
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("initial entry")]
    [InlineData("detailed entry")]
    [InlineData("dependencies")]
    [InlineData("dependency entry")]
    [InlineData("after entry")]
    [InlineData("until entry")]
    [InlineData("view entry")]
    [InlineData("null binding")]
    [InlineData("null operation")]
    [InlineData("missing transport")]
    [InlineData("missing operation")]
    [InlineData("missing http")]
    [InlineData("missing method")]
    [InlineData("missing path")]
    [InlineData("inputs")]
    [InlineData("input entry")]
    [InlineData("after")]
    [InlineData("until")]
    [InlineData("views")]
    [InlineData("source fields")]
    [InlineData("source parameters")]
    [InlineData("source field entry")]
    [InlineData("view parameters")]
    [InlineData("view result")]
    [InlineData("bindings")]
    public void MalformedNestedCollectionsAndBindings_AreRejected(string kind)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var query = Assert.Single(registration.Queryables);
        var step = Step("/processes/steps/start");
        var binding = Http("execute", "POST", "/processes/execute");
        registration = kind switch
        {
            "initial" => registration with { Processes = [process with { InitialSteps = null! }] },
            "initial entry" => registration with { Processes = [process with { InitialSteps = [null!] }] },
            "detailed entry" => registration with { Processes = [process with { Steps = [null!] }] },
            "dependencies" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { DependsOn = null! } }] }] },
            "dependency entry" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { DependsOn = [null!] } }] }] },
            "after entry" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { AvailableAfter = [null!] } }] }] },
            "until entry" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { AvailableUntil = [null!] } }] }] },
            "view entry" => registration with { Queryables = [query with { Views = [null!] }] },
            "null binding" => registration with { Processes = [process with { Bindings = null! }] },
            "null operation" => registration with { Processes = [process with { Bindings = [null!] }] },
            "missing transport" => registration with { Processes = [process with { Bindings = [binding with { Transport = "" }] }] },
            "missing operation" => registration with { Processes = [process with { Bindings = [binding with { Operation = "" }] }] },
            "missing http" => registration with { Processes = [process with { Bindings = [binding with { Http = null }] }] },
            "missing method" => registration with { Processes = [process with { Bindings = [Http("execute", "", "/processes/execute")] }] },
            "missing path" => registration with { Processes = [process with { Bindings = [Http("execute", "POST", null!)] }] },
            "inputs" => registration with { Processes = [process with { Steps = [step with { Inputs = null! }] }] },
            "input entry" => registration with { Processes = [process with { Steps = [step with { Inputs = [null!] }] }] },
            "after" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { AvailableAfter = null! } }] }] },
            "until" => registration with { Processes = [process with { Steps = [step with { Availability = new StepAvailabilityDefinition { AvailableUntil = null! } }] }] },
            "views" => registration with { Queryables = [query with { Views = null! }] },
            "source fields" => registration with { Queryables = [query with { Fields = null! }] },
            "source parameters" => registration with { Queryables = [query with { Parameters = null! }] },
            "source field entry" => registration with { Queryables = [query with { Fields = [null!] }] },
            "view parameters" => registration with { Queryables = [query with { Views = [View("/queryable/scansource/scanview/query") with { Parameters = null! }] }] },
            "view result" => registration with { Queryables = [query with { Views = [View("/queryable/scansource/scanview/query") with { Result = null! }] }] },
            _ => registration with { Queryables = [query with { Bindings = null! }] },
        };

        Assert.NotNull(CreateSut().Validate(registration, Route()));
    }
}

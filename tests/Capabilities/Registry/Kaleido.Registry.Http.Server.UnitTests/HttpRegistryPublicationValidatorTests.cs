namespace Kaleido.Registry.Http.Server.UnitTests;

public sealed class HttpRegistryPublicationValidatorTests : SutFixture
{
    private static HttpRegistryPublicationValidator CreateSut() => new();

    private static RegistryInstanceRegistration Registration() => new()
    {
        ServiceName = "radiology",
        ServiceVersion = "2026-11",
        BuildVersion = "1.0.0-preview.1",
        InstanceId = Guid.NewGuid(),
        Processes = [new ProcessRegistryItem { ServiceName = "radiology", Name = "radiology" }],
        Queryables = [new QueryableRegistryItem { ServiceName = "radiology", Name = "ScanSource" }],
    };

    private static RegistryTransportRoute Route(string path = "/") => new() { Transport = "http", GatewayRoute = path };

    private static RegistryTransportBindings Http(string operation, string method, string path) => new()
    {
        Http = [new RegistryHttpOperation { Operation = operation, Method = method, Path = path }],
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
    public void UnsafeHttpRoot_IsRejected(string route)
    {
        Assert.NotNull(CreateSut().Validate(Registration(), Route(route)));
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
    [InlineData("source", "/queryable/../registry")]
    public void UnsafePublishedCapabilityPath_IsRejected(string kind, string path)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var query = Assert.Single(registration.Queryables);
        registration = kind switch
        {
            "step" => registration with { Processes = [process with { Steps = [new ProcessStepResponse { Name = "OrderScanStep", Bindings = Http("execute", "POST", path) }] }] },
            "source" => registration with { Queryables = [query with { Bindings = Http("query", "POST", path) }] },
            "view" => registration with { Queryables = [query with { Views = [new QueryableRegistryViewItem { Name = "ScanView", Bindings = Http("query", "POST", path) }] }] },
            "state" => registration with { Processes = [process with { Bindings = Http("state", "GET", path) }] },
            _ => registration with { Processes = [process with { Bindings = Http("execute", "POST", path) }] },
        };

        Assert.NotNull(CreateSut().Validate(registration, Route()));
    }

    [Fact]
    public void SafePublishedPaths_AreAccepted()
    {
        var registration = Registration();
        registration = registration with
        {
            Processes = [Assert.Single(registration.Processes) with { Bindings = Http("execute", "POST", "/processes/execute") }],
            Queryables = [Assert.Single(registration.Queryables) with { Bindings = Http("query", "POST", "/queryable/scansource/query") }],
        };

        Assert.Null(CreateSut().Validate(registration, Route()));
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("dependencies")]
    [InlineData("fields")]
    [InlineData("field")]
    [InlineData("after")]
    [InlineData("until")]
    [InlineData("views")]
    [InlineData("source fields")]
    [InlineData("source parameters")]
    [InlineData("source outputs")]
    [InlineData("view parameters")]
    [InlineData("view outputs")]
    [InlineData("bindings")]
    public void NullNestedCollections_AreRejected(string kind)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var query = Assert.Single(registration.Queryables);
        registration = kind switch
        {
            "initial" => registration with { Processes = [process with { InitialSteps = null! }] },
            "dependencies" => registration with { Processes = [process with { Steps = [new ProcessStepResponse { Name = "Step", Dependencies = null! }] }] },
            "fields" => registration with { Processes = [process with { Steps = [new ProcessStepResponse { Name = "Step", Fields = null! }] }] },
            "field" => registration with { Processes = [process with { Steps = [new ProcessStepResponse { Name = "Step", Fields = [null!] }] }] },
            "after" => registration with { Processes = [process with { Steps = [new ProcessStepResponse { Name = "Step", AvailableAfter = null! }] }] },
            "until" => registration with { Processes = [process with { Steps = [new ProcessStepResponse { Name = "Step", AvailableUntil = null! }] }] },
            "views" => registration with { Queryables = [query with { Views = null! }] },
            "source fields" => registration with { Queryables = [query with { Fields = null! }] },
            "source parameters" => registration with { Queryables = [query with { Parameters = null! }] },
            "source outputs" => registration with { Queryables = [query with { OutputFields = null! }] },
            "view parameters" => registration with { Queryables = [query with { Views = [new QueryableRegistryViewItem { Name = "ScanView", Parameters = null! }] }] },
            "view outputs" => registration with { Queryables = [query with { Views = [new QueryableRegistryViewItem { Name = "ScanView", OutputFields = null! }] }] },
            _ => registration with { Processes = [process with { Bindings = new RegistryTransportBindings { Http = null! } }] },
        };

        Assert.NotNull(CreateSut().Validate(registration, Route()));
    }
}

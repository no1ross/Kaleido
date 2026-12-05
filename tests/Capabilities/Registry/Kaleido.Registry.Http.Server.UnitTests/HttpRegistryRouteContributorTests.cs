using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Http.Server.UnitTests;

public sealed class HttpRegistryRouteContributorTests : SutFixture
{
    private static HttpRegistryRouteContributor CreateSut() => new();

    private static ServiceDefinition Service(IReadOnlyList<ProcessDefinition> processes, IReadOnlyList<QueryableDefinition> queryables) => new()
    {
        Id = new ServiceReference { Name = "clinic", Version = "1" },
        Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        Processes = processes,
        Queryables = queryables,
    };

    private static BindingDefinition Http() => new()
    {
        Transport = "http",
        Operation = "query",
        Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/catalog/query" },
    };

    [Fact]
    public void Route_UsesOnlyInstalledHttpBindingsFromCapabilitiesAndViews()
    {
        var step = new StepDefinition
        {
            Id = "Start",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
            Bindings = [Http()],
        };
        var process = new ProcessDefinition { Id = "clinic", Steps = [step] };
        var view = new QueryableViewDefinition
        {
            Id = "Recent",
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
            Bindings = [Http()],
        };
        var source = new QueryableDefinition { Id = "Catalog", Views = [view] };

        Assert.Equal("/", CreateSut().Route(Service([process], [source]))?.Http?.BasePath);
        Assert.Equal("/", CreateSut().Route(Service([process with { Steps = [] }], [source]))?.Http?.BasePath);
        Assert.Equal("/", CreateSut().Route(Service([process with { Bindings = [Http()], Steps = [] }], []))?.Http?.BasePath);
    }

    [Fact]
    public void Route_WithoutHttpBinding_DoesNotInferAnOriginOrAnotherTransport()
    {
        var grpc = new BindingDefinition
        {
            Transport = "grpc",
            Operation = "query",
            Grpc = new GrpcBindingDefinition { Service = "kaleido.grpc.v1.KaleidoQueryable", Method = "Query" },
        };
        Assert.Null(CreateSut().Route(Service([], [new QueryableDefinition { Id = "Catalog", Bindings = [grpc] }])));
        Assert.Null(CreateSut().Route(Service([], [])));
    }
}

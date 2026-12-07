using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Control.Grpc.Server.UnitTests;

public sealed class GrpcRegistryPublicationValidatorTests : SutFixture
{
    private static GrpcRegistryPublicationValidator CreateSut() => new();

    private static RegistryRegistration Registration() => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Service = new ServiceReference { Name = "clinic", Version = "1" },
        BuildVersion = "1",
        InstanceId = Guid.NewGuid(),
        Processes = [new ProcessDefinition
        {
            Id = "clinic",
            Bindings = [ProcessBinding()],
            Steps = [new StepDefinition
            {
                Id = "ReviewOrderStep",
                Availability = new StepAvailabilityDefinition(),
                Behavior = new StepBehaviorDefinition { Purpose = StepPurposeNames.Operation },
                Bindings = [ProcessBinding()],
            }],
        }],
        Queryables = [new QueryableDefinition
        {
            Id = "CatalogSource",
            Bindings = [QueryBinding()],
            Views = [new QueryableViewDefinition
            {
                Id = "CatalogView",
                Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "string" } },
                Bindings = [QueryBinding()],
            }],
        }],
    };

    private static BindingDefinition ProcessBinding() => new()
    {
        Transport = "grpc",
        Operation = "execute",
        Grpc = new GrpcBindingDefinition { Service = "kaleido.process.v1.KaleidoProcess", Method = "Execute" },
    };

    private static BindingDefinition QueryBinding() => new()
    {
        Transport = "grpc",
        Operation = "query",
        Grpc = new GrpcBindingDefinition { Service = "kaleido.queryable.v1.KaleidoQueryable", Method = "Query" },
    };

    [Fact]
    public void DefaultRoute_NamesOnlyGrpcWhenABindingExists()
    {
        var registration = Registration();
        Assert.Equal(new TransportRouteDefinition { Transport = "grpc" }, CreateSut().DefaultRoute(registration));
        Assert.Null(CreateSut().DefaultRoute(registration with { Processes = [], Queryables = [] }));
    }

    [Fact]
    public void ValidPublication_HasNoNetworkDestinationOrHttpRoot()
    {
        Assert.Null(CreateSut().Validate(Registration(), new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void StateReadMethod_IsAllowedOnTheProcessButNotOnAStep()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var state = new BindingDefinition
        {
            Transport = "grpc",
            Operation = "state",
            Grpc = new GrpcBindingDefinition { Service = "kaleido.process.v1.KaleidoProcess", Method = "GetState" },
        };
        var withState = registration with { Processes = [process with { Bindings = [.. process.Bindings, state] }] };
        Assert.Null(CreateSut().Validate(withState, new TransportRouteDefinition { Transport = "grpc" }));
        var step = Assert.Single(process.Steps);
        var stepWithState = registration with { Processes = [process with { Steps = [step with { Bindings = [state] }] }] };
        Assert.NotNull(CreateSut().Validate(stepWithState, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void HttpDetailOnGrpcRoute_IsRefused()
    {
        var route = new TransportRouteDefinition { Transport = "grpc", Http = new HttpRouteDefinition { BasePath = "/" } };
        Assert.NotNull(CreateSut().Validate(Registration(), route));
    }

    [Theory]
    [InlineData("http://invalid", "Execute", "execute")]
    [InlineData("kaleido.process.v1.KaleidoProcess", "Other/Method", "execute")]
    [InlineData("kaleido.process.v1.KaleidoProcess", "Execute", "invalid")]
    public void InvalidProcessServiceMethodOrOperation_IsRefused(string service, string method, string operation)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with
        {
            Processes = [process with
            {
                Bindings = [new BindingDefinition
                {
                    Transport = "grpc", Operation = operation,
                    Grpc = new GrpcBindingDefinition { Service = service, Method = method },
                }],
            }],
        };
        Assert.NotNull(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void InvalidQueryableMethod_IsRefused()
    {
        var registration = Registration();
        var queryable = Assert.Single(registration.Queryables);
        registration = registration with
        {
            Queryables = [queryable with
            {
                Bindings = [new BindingDefinition
                {
                    Transport = "grpc", Operation = "query",
                    Grpc = new GrpcBindingDefinition { Service = "kaleido.queryable.v1.KaleidoQueryable", Method = "/Unknown" },
                }],
            }],
        };
        Assert.NotNull(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void AGrpcBindingWithHttpDetails_IsRefused()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with
        {
            Processes = [process with
            {
                Bindings = [ProcessBinding() with
                {
                    Http = new HttpBindingDefinition { Method = "POST", Path = "/processes/execute" },
                }],
            }],
        };
        Assert.NotNull(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }
}

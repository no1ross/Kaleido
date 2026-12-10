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

    [Theory]
    [InlineData("http")]
    [InlineData("")]
    public void RouteWithNonGrpcTransport_IsRefused(string transport)
    {
        Assert.Equal("A gRPC route must name only the grpc transport, without an HTTP root or a destination.",
            CreateSut().Validate(Registration(), new TransportRouteDefinition { Transport = transport }));
    }

    [Fact]
    public void RouteTransportAndBindingTransport_AreCaseInsensitive()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with
        {
            Processes = [process with { Bindings = [ProcessBinding() with { Transport = "GRPC" }] }],
        };
        Assert.Equal(new TransportRouteDefinition { Transport = "grpc" }, CreateSut().DefaultRoute(registration));
        Assert.Null(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "GRPC" }));
    }

    [Theory]
    [InlineData("process", "query")]
    [InlineData("step", "state")]
    [InlineData("source", "execute")]
    [InlineData("view", "state")]
    public void GrpcOperationMustMatchItsCapabilityLocation(string location, string operation)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var step = Assert.Single(process.Steps);
        var source = Assert.Single(registration.Queryables);
        var view = Assert.Single(source.Views);
        var binding = ProcessBinding() with { Operation = operation };
        registration = location switch
        {
            "process" => registration with { Processes = [process with { Bindings = [binding] }] },
            "step" => registration with { Processes = [process with { Steps = [step with { Bindings = [binding] }] }] },
            "source" => registration with { Queryables = [source with { Bindings = [binding] }] },
            "view" => registration with { Queryables = [source with { Views = [view with { Bindings = [binding] }] }] },
            _ => throw new ArgumentOutOfRangeException(nameof(location)),
        };
        Assert.Equal("A gRPC binding must name a supported capability operation, protobuf service and method without HTTP details.",
            CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Theory]
    [InlineData("process")]
    [InlineData("step")]
    [InlineData("source")]
    [InlineData("view")]
    public void GrpcBindingWithoutProtobufDescriptor_IsRefusedAtEveryLocation(string location)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var step = Assert.Single(process.Steps);
        var source = Assert.Single(registration.Queryables);
        var view = Assert.Single(source.Views);
        var binding = ProcessBinding() with { Grpc = null };
        registration = location switch
        {
            "process" => registration with { Processes = [process with { Bindings = [binding] }] },
            "step" => registration with { Processes = [process with { Steps = [step with { Bindings = [binding] }] }] },
            "source" => registration with { Queryables = [source with { Bindings = [binding] }] },
            "view" => registration with { Queryables = [source with { Views = [view with { Bindings = [binding] }] }] },
            _ => throw new ArgumentOutOfRangeException(nameof(location)),
        };
        Assert.NotNull(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Theory]
    [InlineData("Service", "Execute")]
    [InlineData("pkg..Service", "Execute")]
    [InlineData("pkg.1Service", "Execute")]
    [InlineData("pkg.Service-Name", "Execute")]
    [InlineData("pkg.Service", "")]
    [InlineData("pkg.Service", "1Execute")]
    [InlineData("pkg.Service", "Get-State")]
    public void ProtobufIdentifierMustBeQualifiedAndUseAsciiIdentifierCharacters(string service, string method)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var binding = ProcessBinding() with { Grpc = new GrpcBindingDefinition { Service = service, Method = method } };
        registration = registration with { Processes = [process with { Bindings = [binding] }] };
        Assert.NotNull(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Theory]
    [InlineData(256, 7)]
    [InlineData(11, 129)]
    public void ProtobufServiceAndMethodLengthLimits_AreEnforced(int serviceLength, int methodLength)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var binding = ProcessBinding() with
        {
            Grpc = new GrpcBindingDefinition
            {
                Service = "p." + new string('S', serviceLength - 2),
                Method = new string('M', methodLength),
            },
        };
        registration = registration with { Processes = [process with { Bindings = [binding] }] };
        Assert.NotNull(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void ViewOnlyQueryAndProcessStateOnly_AreCallable()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var source = Assert.Single(registration.Queryables);
        registration = registration with
        {
            Processes = [process with { Bindings = [ProcessBinding() with { Operation = "state" }], Steps = [] }],
            Queryables = [source with { Bindings = [], Views = [Assert.Single(source.Views)] }],
        };
        Assert.Equal(new TransportRouteDefinition { Transport = "grpc" }, CreateSut().DefaultRoute(registration));
        Assert.Null(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void NonGrpcBindingsAtEveryCapabilityLocation_DoNotInvalidateGrpcPublication()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var step = Assert.Single(process.Steps);
        var source = Assert.Single(registration.Queryables);
        var view = Assert.Single(source.Views);
        var http = ProcessBinding() with { Transport = "http", Grpc = null };
        registration = registration with
        {
            Processes = [process with { Bindings = [ProcessBinding(), http], Steps = [step with { Bindings = [http] }] }],
            Queryables = [source with { Bindings = [http], Views = [view with { Bindings = [http] }] }],
        };
        Assert.Null(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void ViewQueryAlone_ProvidesACallableGrpcRoute()
    {
        var registration = Registration();
        var source = Assert.Single(registration.Queryables);
        registration = registration with
        {
            Processes = [],
            Queryables = [source with { Bindings = [] }],
        };
        Assert.Equal(new TransportRouteDefinition { Transport = "grpc" }, CreateSut().DefaultRoute(registration));
        Assert.Null(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void StepExecuteAlone_ProvidesACallableGrpcRoute()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        registration = registration with
        {
            Processes = [process with { Bindings = [] }],
            Queryables = [],
        };
        Assert.Equal(new TransportRouteDefinition { Transport = "grpc" }, CreateSut().DefaultRoute(registration));
        Assert.Null(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void MaximumLengthProtobufIdentifiers_AreCallable()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var binding = ProcessBinding() with
        {
            Grpc = new GrpcBindingDefinition { Service = "p." + new string('S', 253), Method = "_" + new string('1', 127) },
        };
        registration = registration with { Processes = [process with { Bindings = [binding], Steps = [] }], Queryables = [] };
        Assert.Null(CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void GrpcRouteWithOnlyHttpBindings_IsNotCallable()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var http = ProcessBinding() with { Transport = "http", Grpc = null };
        registration = registration with
        {
            Processes = [process with { Bindings = [http], Steps = [] }],
            Queryables = [],
        };
        Assert.Null(CreateSut().DefaultRoute(registration));
        Assert.Equal("A gRPC route has no callable gRPC capability binding.",
            CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Theory]
    [InlineData("null-step")]
    [InlineData("step-without-bindings")]
    [InlineData("null-view")]
    [InlineData("view-without-bindings")]
    public void MalformedNestedCapabilityEntries_AreRefusedWithoutPublishing(string malformed)
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var step = Assert.Single(process.Steps);
        var source = Assert.Single(registration.Queryables);
        var view = Assert.Single(source.Views);
        registration = malformed switch
        {
            "null-step" => registration with { Processes = [process with { Steps = [null!] }] },
            "step-without-bindings" => registration with { Processes = [process with { Steps = [step with { Bindings = null! }] }] },
            "null-view" => registration with { Queryables = [source with { Views = [null!] }] },
            _ => registration with { Queryables = [source with { Views = [view with { Bindings = null! }] }] },
        };

        Assert.Equal("A gRPC binding must name a supported capability operation, protobuf service and method without HTTP details.",
            CreateSut().Validate(registration, new TransportRouteDefinition { Transport = "grpc" }));
    }

    [Fact]
    public void DefaultRoute_IgnoresMalformedNestedEntriesRatherThanInferringAnUnsafeRoute()
    {
        var registration = Registration();
        var process = Assert.Single(registration.Processes);
        var source = Assert.Single(registration.Queryables);
        Assert.Null(CreateSut().DefaultRoute(registration with
        {
            Processes = [process with { Bindings = [null!], Steps = null! }],
            Queryables = [source with { Bindings = null!, Views = null! }],
        }));
        Assert.Null(CreateSut().DefaultRoute(registration with
        {
            Processes = [process with { Bindings = null!, Steps = [null!] }],
            Queryables = [source with { Bindings = [], Views = [null!] }],
        }));
        Assert.Null(CreateSut().DefaultRoute(registration with
        {
            Processes = [process with { Bindings = [], Steps = [Assert.Single(process.Steps) with { Bindings = null! }] }],
            Queryables = [source with { Bindings = [], Views = [Assert.Single(source.Views) with { Bindings = null! }] }],
        }));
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

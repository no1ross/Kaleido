using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class GrpcRegistryRouteContributorTests : SutFixture
{
    private static GrpcRegistryRouteContributor CreateSut() => new();

    [Fact]
    public void Route_RecognizesNestedStepAndViewBindingsWithoutInventingAServiceOrigin()
    {
        var service = new ServiceDefinition
        {
            Id = new ServiceReference { Name = "clinic", Version = "1" },
            Availability = new AvailabilityDefinition { Status = "notReported" },
            Processes = [new ProcessDefinition
            {
                Id = "clinic",
                Steps = [new StepDefinition
                {
                    Id = "Review",
                    Availability = new StepAvailabilityDefinition(),
                    Behavior = new StepBehaviorDefinition { Purpose = "operation" },
                    Bindings = [new BindingDefinition
                    {
                        Transport = "grpc", Operation = "execute",
                        Grpc = new GrpcBindingDefinition { Service = "kaleido.process.v1.KaleidoProcess", Method = "Execute" },
                    }],
                }],
            }],
            Queryables = [new QueryableDefinition
            {
                Id = "Catalog",
                Views = [new QueryableViewDefinition
                {
                    Id = "Visible",
                    Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "object" } },
                    Bindings = [new BindingDefinition
                    {
                        Transport = "grpc", Operation = "query",
                        Grpc = new GrpcBindingDefinition { Service = "kaleido.queryable.v1.KaleidoQueryable", Method = "Query" },
                    }],
                }],
            }],
        };

        var fromStep = CreateSut().Route(service with { Queryables = [] });
        var fromView = CreateSut().Route(service with { Processes = [] });

        Assert.Equal("grpc", fromStep?.Transport);
        Assert.Equal("grpc", fromView?.Transport);
        Assert.Null(fromView?.Http);
    }

    [Fact]
    public void Route_AdvertisesGrpcOnlyWhenAnInstalledCapabilityPublishesItsBinding()
    {
        var service = new ServiceDefinition
        {
            Id = new ServiceReference { Name = "clinic", Version = "1" },
            Availability = new AvailabilityDefinition { Status = "notReported" },
            Queryables = [new QueryableDefinition { Id = "CatalogSource", Bindings = [new BindingDefinition
            {
                Transport = "grpc", Operation = "query",
                Grpc = new GrpcBindingDefinition { Service = "kaleido.queryable.v1.KaleidoQueryable", Method = "Query" },
            }] }],
        };

        Assert.Equal(new TransportRouteDefinition { Transport = "grpc" }, CreateSut().Route(service));
        Assert.Null(CreateSut().Route(service with { Queryables = [] }));
    }
}

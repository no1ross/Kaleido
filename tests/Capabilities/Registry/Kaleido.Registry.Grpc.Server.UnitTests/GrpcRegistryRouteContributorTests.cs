using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Grpc.Server.UnitTests;

public sealed class GrpcRegistryRouteContributorTests : SutFixture
{
    private static GrpcRegistryRouteContributor CreateSut() => new();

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

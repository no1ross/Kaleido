using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Registry.UnitTests;

public sealed class KaleidoLocalRegistryRoutesTests : Kaleido.UnitTests.SutFixture
{
    private readonly Mock<IRegistryV1DefinitionSource> definitions = new();

    private KaleidoLocalRegistryRoutes CreateSut(ServiceDefinition service, params IRegistryV1RouteContributor[] contributors)
    {
        definitions.Setup(x => x.Service()).Returns(service);
        return new KaleidoLocalRegistryRoutes(definitions.Object, contributors);
    }

    private static ServiceDefinition Service(params string[] transports) => new()
    {
        Id = new ServiceReference { Name = "clinic", Version = "1" },
        Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
        Queryables = [new QueryableDefinition
        {
            Id = "Catalog",
            Bindings = [.. transports.Select(transport => new BindingDefinition { Transport = transport, Operation = "query" })],
        }],
    };

    [Fact]
    public void Route_CombinesIndependentContributorsUnderTheSameLogicalIdentity()
    {
        var service = Service("http", "grpc");
        var http = new TransportRouteDefinition { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/" } };
        var grpc = new TransportRouteDefinition { Transport = "grpc" };
        var httpContributor = new Mock<IRegistryV1RouteContributor>();
        var grpcContributor = new Mock<IRegistryV1RouteContributor>();
        httpContributor.Setup(x => x.Route(service)).Returns(http);
        grpcContributor.Setup(x => x.Route(service)).Returns(grpc);

        var sut = CreateSut(service, httpContributor.Object, grpcContributor.Object);
        var route = sut.Route();

        Assert.Same(route, sut.Route());
        Assert.Same(service.Id, route.Service);
        Assert.Equal([http, grpc], route.Transports);
        definitions.Verify(x => x.Service(), Times.Once);
        httpContributor.Verify(x => x.Route(service), Times.Once);
        grpcContributor.Verify(x => x.Route(service), Times.Once);
    }

    [Fact]
    public void Route_WithoutContributors_HasNoTransport()
    {
        var route = CreateSut(Service()).Route();
        Assert.Empty(route.Transports);
    }

    [Theory]
    [InlineData("HTTP", "http")]
    [InlineData("grpc", "grpc")]
    public void Route_RejectsDuplicateTransportNames(string first, string second)
    {
        var service = Service(first, second);
        var contributors = new[] { new Mock<IRegistryV1RouteContributor>(), new Mock<IRegistryV1RouteContributor>() };
        contributors[0].Setup(x => x.Route(service)).Returns(new TransportRouteDefinition { Transport = first });
        contributors[1].Setup(x => x.Route(service)).Returns(new TransportRouteDefinition { Transport = second });

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut(service, contributors[0].Object, contributors[1].Object).Route());
    }

    [Fact]
    public void Route_RejectsATransportWithoutAPublishedBinding()
    {
        var service = Service("http");
        var contributor = new Mock<IRegistryV1RouteContributor>();
        contributor.Setup(x => x.Route(service)).Returns(new TransportRouteDefinition { Transport = "grpc" });

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut(service, contributor.Object).Route());
    }
}

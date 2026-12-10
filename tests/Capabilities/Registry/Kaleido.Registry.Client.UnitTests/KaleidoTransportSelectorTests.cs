using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Client.UnitTests;

public sealed class KaleidoTransportSelectorTests : Kaleido.UnitTests.SutFixture
{
    private static readonly TransportRouteDefinition Http = new() { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/clinic/1" } };
    private static readonly TransportRouteDefinition Grpc = new() { Transport = "grpc" };

    private static KaleidoTransportSelector CreateSut() => new();

    [Fact]
    public void Select_RejectsAnAmbiguousClientRegistration()
    {
        Assert.Throws<KaleidoConfigurationException>(() => CreateSut().Select([Http, Grpc], ["http", "grpc"]));
    }

    [Fact]
    public void Select_UsesTheExplicitGrpcClientWhenTheHostImplementsBoth()
    {
        Assert.Same(Grpc, CreateSut().Select([Http, Grpc], ["grpc"]));
    }

    [Fact]
    public void Select_UsesThePublishedHttpRouteWhenOnlyHttpIsImplemented()
    {
        Assert.Same(Http, CreateSut().Select([Grpc, Http], ["http"]));
        Assert.Equal("/clinic/1", Http.Http?.BasePath);
    }

    [Fact]
    public void Select_WithoutACommonTransport_ReturnsNone()
    {
        Assert.Null(CreateSut().Select([Grpc], ["http"]));
    }

    [Fact]
    public void Select_UsesHttpWhenTheServiceHasNoGrpcRoute()
    {
        Assert.Same(Http, CreateSut().Select([Http], ["http"]));
    }

    [Fact]
    public void Select_DoesNotInventAnHttpRouteForGrpcOnlyServices()
    {
        Assert.Same(Grpc, CreateSut().Select([Grpc], ["grpc"]));
        Assert.Null(CreateSut().Select([Grpc], ["http"]));
    }
}

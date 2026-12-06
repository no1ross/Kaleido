using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.Server.UnitTests;

public sealed class QueryableGrpcServerServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddQueryableGrpcServer_RequiresTheActualRuntimeAndServer()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(builder.Object.AddQueryableGrpcServer);

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, failure.Code);
    }

    [Fact]
    public void AddQueryableGrpcServer_InstallsTheActualQueryAndBindingAdapters()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Mock.Of<IQueryableService>());
        services.AddSingleton(new KaleidoServerOptions { AuthorizationMode = KaleidoAuthorizationMode.Authenticated });
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddQueryableGrpcServer());

        Assert.Single(services, service => service.ServiceType == typeof(IQueryableGrpcRequestMapper));
        Assert.Single(services, service => service.ServiceType.Name == "IQueryableV1BindingContributor");
    }
}

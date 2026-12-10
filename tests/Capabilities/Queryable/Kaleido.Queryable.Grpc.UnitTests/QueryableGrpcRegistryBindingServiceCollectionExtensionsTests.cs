using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Queryable.Grpc.UnitTests;

public sealed class QueryableGrpcRegistryBindingServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddQueryableGrpcBindings_RegistersTheContributorOnce()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        builder.Object.AddQueryableGrpcBindings().AddQueryableGrpcBindings();

        var registration = Assert.Single(services, service => service.ImplementationType == typeof(QueryableGrpcRegistryBindingContributor));
        Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);
        Assert.Equal("IQueryableV1BindingContributor", registration.ServiceType.Name);
    }

    [Fact]
    public void AddQueryableGrpcBindings_RejectsANullBuilder() =>
        Assert.Throws<ArgumentNullException>(() => QueryableGrpcRegistryBindingServiceCollectionExtensions.AddQueryableGrpcBindings(null!));
}

using Kaleido.Grpc.Server.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Grpc.Server.UnitTests;

public sealed class KaleidoGrpcServerServiceCollectionExtensionsTests : SutFixture
{
    private static IKaleidoBuilder CreateBuilder(IServiceCollection services) =>
        services.AddKaleido(new ConfigurationBuilder().Build(), new KaleidoServiceOptions
        {
            ServiceName = "test-service",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoServiceOptions).Assembly],
        }).AddServer();

    [Fact]
    public void AddGrpcServerAuthorization_NullBuilder_Throws()
    {
        IKaleidoBuilder? builder = null;
        Assert.Throws<ArgumentNullException>(() => builder!.AddGrpcServerAuthorization());
    }

    [Fact]
    public void AddGrpcServerAuthorization_RegistersScopedGateAndAspNetServices()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);

        Assert.Same(builder, builder.AddGrpcServerAuthorization());
        var descriptor = Assert.Single(services, x => x.ServiceType == typeof(IKaleidoGrpcAuthorizer));
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
        Assert.Equal(typeof(KaleidoGrpcAuthorizer), descriptor.ImplementationType);
        Assert.Contains(services, x => x.ServiceType == typeof(IAuthorizationService));
        Assert.Contains(services, x => x.ServiceType == typeof(IAuthorizationPolicyProvider));

        services.AddRouting();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.IsType<KaleidoGrpcAuthorizer>(scope.ServiceProvider.GetRequiredService<IKaleidoGrpcAuthorizer>());
    }

    [Fact]
    public void AddGrpcServerAuthorization_Twice_DoesNotDuplicateTheGate()
    {
        var services = new ServiceCollection();
        var builder = CreateBuilder(services);
        builder.AddGrpcServerAuthorization().AddGrpcServerAuthorization();

        Assert.Single(services, x => x.ServiceType == typeof(IKaleidoGrpcAuthorizer));
    }
}

using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Clients.Hosting.UnitTests;

public sealed class MixedClientRegistrationTests : SutFixture
{
    [Fact]
    public void EnableIfBoth_RequiresBothCapabilityFactoriesBeforeReplacingTheNeutralRegistrations()
    {
        var target = new KaleidoDirectServiceTarget
        {
            ServiceName = "clinic",
            ServiceVersion = "1",
            BaseUrl = "https://clinic.internal/",
            Transport = "grpc",
        };
        var services = new ServiceCollection();
        services.AddSingleton(new KaleidoDirectTargets([target]));
        services.AddScoped(_ => Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddKeyedScoped<IKaleidoRegistryTargetResolver>("http", (_, _) => Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddKeyedScoped<IKaleidoRegistryTargetResolver>("grpc", (_, _) => Mock.Of<IKaleidoRegistryTargetResolver>());
        services.AddScoped(_ => Mock.Of<IKaleidoProcessorClientFactory>());
        services.AddKeyedScoped<IKaleidoProcessorClientFactory>("http", (_, _) => Mock.Of<IKaleidoProcessorClientFactory>());
        services.AddKeyedScoped<IKaleidoProcessorClientFactory>("grpc", (_, _) => Mock.Of<IKaleidoProcessorClientFactory>());
        services.AddScoped(_ => Mock.Of<IKaleidoQueryableClientFactory>());
        services.AddKeyedScoped<IKaleidoQueryableClientFactory>("http", (_, _) => Mock.Of<IKaleidoQueryableClientFactory>());

        var failure = Assert.Throws<KaleidoConfigurationException>(() => services.EnableIfBoth([target]));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.Single(services, service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver) && service.ServiceKey is null);
    }
}

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Clients.UnitTests;

public sealed class KaleidoClientsServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private static IKaleidoBuilder Builder() =>
        new ServiceCollection().AddKaleido(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:BaseUrl"] = "https://gateway.internal",
        }).Build(), new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoClientsServiceCollectionExtensionsTests).Assembly],
        });

    [Fact]
    public void AddClients_RegistersAllThreeWithoutJoiningTheCentralRegistry()
    {
        var builder = Builder().AddClients();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>());
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), host => host.GetType().Name is "ControlRegistryRegistrar" or "CentralRegistrySync");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddClients_CentralParticipationInEitherOrderStartsOneLifecycle(bool bundleFirst)
    {
        var builder = Builder();
        if (bundleFirst)
        {
            builder.AddClients().AddRegistryHttpParticipation();
        }
        else
        {
            builder.AddRegistryHttpParticipation().AddClients();
        }

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "ControlRegistryRegistrar");
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "CentralRegistrySync");
    }
}

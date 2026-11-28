using Kaleido.Registry.Http.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Clients.Http.UnitTests;

public sealed class KaleidoClientsHttpServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private static IKaleidoBuilder Builder() =>
        new ServiceCollection().AddKaleido(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kaleido:BaseUrl"] = "https://gateway.internal",
        }).Build(), new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoClientsHttpServiceCollectionExtensionsTests).Assembly],
        });

    [Fact]
    public void AddHttpClients_RegistersAllThreeWithoutJoiningTheCentralRegistry()
    {
        var builder = Builder().AddHttpClients();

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
    public void AddHttpClients_CentralParticipationInEitherOrderStartsOneLifecycle(bool bundleFirst)
    {
        var builder = Builder();
        if (bundleFirst)
        {
            builder.AddHttpClients().AddRegistryHttpParticipation();
        }
        else
        {
            builder.AddRegistryHttpParticipation().AddHttpClients();
        }

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "ControlRegistryRegistrar");
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "CentralRegistrySync");
    }
}

using Kaleido.Exceptions;
using Kaleido.Transport.Client.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Clients.UnitTests;

public sealed class KaleidoClientsServiceCollectionExtensionsTests : Kaleido.UnitTests.SutFixture
{
    private static IKaleidoBuilder Builder(Dictionary<string, string?>? settings = null) =>
        new ServiceCollection().AddKaleido(new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>
        {
            ["Kaleido:Client:BaseUrl"] = "https://gateway.internal",
        }).Build(), new()
        {
            ServiceName = "reader",
            ServiceVersion = "1",
            Assemblies = [typeof(KaleidoClientsServiceCollectionExtensionsTests).Assembly],
        });

    [Fact]
    public void AddClients_BaseUrlHydratesTheCentralRegistryWithoutPublishingAnEmptyService()
    {
        var builder = Builder().AddClients();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>());
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "ControlRegistryRegistrar");
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "CentralRegistrySync");
    }

    [Fact]
    public void AddClients_CodeSuppliedBaseUrlSelectsCentralHydration()
    {
        var builder = Builder([]).AddClients(new KaleidoClientOptions { BaseUrl = "https://gateway.internal" });

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "CentralRegistrySync");
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), host => host.GetType().Name == "KaleidoLocalRegistryWarmup");
    }

    [Fact]
    public void AddClients_DirectTargetsWarmLocalRegistryWithoutCentralParticipation()
    {
        var builder = Builder(new()
        {
            ["Kaleido:Client:Targets:0:ServiceName"] = "orders",
            ["Kaleido:Client:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Client:Targets:0:BaseUrl"] = "https://orders.internal/",
        }).AddClients();

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Single(provider.GetServices<IHostedService>(), host => host.GetType().Name == "KaleidoLocalRegistryWarmup");
        Assert.DoesNotContain(provider.GetServices<IHostedService>(), host => host.GetType().Name is "CentralRegistrySync" or "ControlRegistryRegistrar");
    }

    [Fact]
    public void AddClients_RejectsBaseUrlWithDirectTargets()
    {
        var builder = Builder(new()
        {
            ["Kaleido:Client:BaseUrl"] = "https://gateway.internal/",
            ["Kaleido:Client:Targets:0:ServiceName"] = "orders",
            ["Kaleido:Client:Targets:0:ServiceVersion"] = "1",
            ["Kaleido:Client:Targets:0:BaseUrl"] = "https://orders.internal/",
        });

        Assert.Throws<KaleidoConfigurationException>(() => builder.AddClients());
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

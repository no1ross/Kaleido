using Kaleido.Exceptions;
using Kaleido.UnitTests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Process.UnitTests;

public sealed class ProcessPurgeServiceCollectionExtensionsTests : SutFixture
{
    private static IKaleidoBuilder Builder(IServiceCollection services, IReadOnlyDictionary<string, string?>? values = null, bool withStore = true)
    {
        if (withStore)
        {
            services.AddScoped<IProcessContextStore>(_ => Mock.Of<IProcessContextStore>());
        }

        return services.AddKaleido(new ConfigurationBuilder().AddInMemoryCollection(values ?? new Dictionary<string, string?>()).Build(), new()
        {
            ServiceName = "orders",
            ServiceVersion = "2",
            Assemblies = [typeof(ProcessServiceCollectionExtensionsTests.TestStep).Assembly],
            TypeFilter = type => type == typeof(ProcessServiceCollectionExtensionsTests.TestStep),
        });
    }

    [Fact]
    public void AddProcess_DoesNotScheduleCleanup()
    {
        var services = new ServiceCollection();
        Builder(services).AddProcess();

        Assert.DoesNotContain(services, x => x.ImplementationType == typeof(ProcessorPurgeService));
    }

    [Fact]
    public void AddProcessPurge_IsExplicitAndOverlaysCodeSettings()
    {
        var services = new ServiceCollection();
        var builder = Builder(services, new Dictionary<string, string?>
        {
            ["Kaleido:Process:Purge:Retention"] = "120.00:00:00",
            ["Kaleido:Process:Purge:RetiredVersions:0"] = "1",
        }).AddProcess();
        var options = new KaleidoProcessPurgeOptions { Retention = TimeSpan.FromDays(60) };

        Assert.Same(builder, builder.AddProcessPurge(options));

        var registered = Assert.IsType<KaleidoProcessPurgeOptions>(Assert.Single(services, x => x.ServiceType == typeof(KaleidoProcessPurgeOptions)).ImplementationInstance);
        Assert.Equal(TimeSpan.FromDays(120), registered.Retention);
        Assert.Equal(["1"], registered.RetiredVersions);
        Assert.Equal(TimeSpan.FromDays(60), options.Retention);
        Assert.Single(services, x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(ProcessorPurgeService));
    }

    [Fact]
    public void AddProcessPurge_WithoutProcessRegistration_Fails()
    {
        var builder = Builder(new ServiceCollection());
        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddProcessPurge());
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

    [Fact]
    public void AddProcessPurge_WithoutContextStore_FailsBeforeHostingStarts()
    {
        var builder = Builder(new ServiceCollection(), withStore: false).AddProcess();
        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddProcessPurge());
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

    [Fact]
    public void AddProcessPurge_CannotRegisterTwice()
    {
        var builder = Builder(new ServiceCollection()).AddProcess();
        builder.AddProcessPurge();
        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddProcessPurge());
        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, error.Code);
    }

    [Fact]
    public void AddProcessPurge_RejectsCurrentVersionInRetiredList()
    {
        var builder = Builder(new ServiceCollection()).AddProcess();
        var error = Assert.Throws<KaleidoConfigurationException>(() => builder.AddProcessPurge(new() { RetiredVersions = ["2"] }));
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }
}

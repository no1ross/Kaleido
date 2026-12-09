using Kaleido.Eventing;
using Kaleido.Exceptions;
using Kaleido.Process;
using Kaleido.Queryable;
using Kaleido.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.Grpc.UnitTests;

public sealed class KaleidoGrpcHostingServiceCollectionExtensionsTests : SutFixture
{
    private static Mock<IKaleidoBuilder> Builder(IServiceCollection services)
    {
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().Build());
        return builder;
    }

    [Fact]
    public void AddGrpcHosting_RequiresAnAppOnlyReaderPolicyBeforeRegistration()
    {
        var services = new ServiceCollection();

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services).Object.AddGrpcHosting());

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Empty(services);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AddGrpcHosting_RejectsIgnoredNeutralOptionsOnAnAlreadyComposedHost(int owner)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new KaleidoServerOptions());
        var chosen = owner switch
        {
            0 => new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader", Server = new KaleidoServerOptions() },
            1 => new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader", Events = new KaleidoEventOptions() },
            2 => new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader", Process = new KaleidoProcessOptions() },
            _ => new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader", Queryable = new KaleidoQueryableOptions() },
        };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services).Object.AddGrpcHosting(chosen));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Single(services);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddGrpcHosting_RequiresNeutralServerBeforeReusingAnExistingCapability(bool process)
    {
        var services = new ServiceCollection();
        if (process)
        {
            services.AddSingleton(Mock.Of<IProcessorRuntime>());
        }
        else
        {
            services.AddSingleton(Mock.Of<IQueryableService>());
        }

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services).Object.AddGrpcHosting(
            new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader" }));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Single(services);
    }

    [Fact]
    public void AddGrpcHosting_RejectsDuplicateComposedRegistration()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new KaleidoGrpcHostingSelection(process: false, queryable: false));

        var failure = Assert.Throws<KaleidoConfigurationException>(() => Builder(services).Object.AddGrpcHosting(
            new KaleidoGrpcHostingOptions { LocalReaderPolicy = "registry-reader" }));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
    }
}

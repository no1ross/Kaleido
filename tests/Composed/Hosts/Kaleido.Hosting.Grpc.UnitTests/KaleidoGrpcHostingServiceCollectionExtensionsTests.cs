using Kaleido.Exceptions;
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

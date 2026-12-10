using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcClientServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddGrpcClientResilience_BindsOverlayRegistersOnceAndRejectsConflicts()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Kaleido:Grpc:Resilience:MaxRetryAttempts"] = "1" }).Build());

        Assert.Same(builder.Object, builder.Object.AddGrpcClientResilience());
        Assert.Same(builder.Object, builder.Object.AddGrpcClientResilience());
        Assert.Same(builder.Object, builder.Object.AddGrpcClientResilience(new KaleidoGrpcResilienceOptions { MaxRetryAttempts = 1 }));
        Assert.Equal(1, services.Single(x => x.ServiceType == typeof(KaleidoGrpcResilienceOptions))
            .ImplementationInstance is KaleidoGrpcResilienceOptions options ? options.MaxRetryAttempts : -1);
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddGrpcClientResilience(
                new KaleidoGrpcResilienceOptions { TotalTimeout = TimeSpan.FromSeconds(12) })).Code);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
        Assert.Same(provider.GetRequiredService<IKaleidoGrpcResilience>(), provider.GetRequiredService<IKaleidoGrpcResilience>());
    }

    [Fact]
    public void AddGrpcClientResilience_RejectsInvalidConfiguredValueBeforeRegistering()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Setup(x => x.Configuration).Returns(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Kaleido:Grpc:Resilience:TotalTimeout"] = "not-a-duration" }).Build());

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions,
            Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddGrpcClientResilience()).Code);
        Assert.Empty(services);
    }

    [Fact]
    public void AddGrpcClientCredentials_RequiresAnExplicitHostProvider()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(builder.Object.AddGrpcClientCredentials);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void AddGrpcClientCredentials_RegistersTheSharedStamperOnce()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IKaleidoGrpcCredentials>());
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddGrpcClientCredentials());
        builder.Object.AddGrpcClientCredentials();

        Assert.Single(services, service => service.ServiceType == typeof(IKaleidoGrpcCredentialStamper)
            && service.ImplementationType == typeof(KaleidoGrpcCredentialStamper));
    }

    [Fact]
    public async Task AddGrpcChannelPool_RegistersDistinctKeyedSingletonsOwnedByProvider()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        var origin = new Uri("https://service.example/");
        Assert.Same(builder.Object, builder.Object.AddGrpcChannelPool("process", GrpcChannel.ForAddress));
        builder.Object.AddGrpcChannelPool("queryable", GrpcChannel.ForAddress);
        GrpcChannel processChannel;
        GrpcChannel queryableChannel;

        using (var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        }))
        {
            var process = provider.GetRequiredKeyedService<IKaleidoGrpcChannelPool>("process");
            var queryable = provider.GetRequiredKeyedService<IKaleidoGrpcChannelPool>("queryable");
            Assert.Same(process, provider.GetRequiredKeyedService<IKaleidoGrpcChannelPool>("process"));
            Assert.NotSame(process, queryable);
            processChannel = process.ForOrigin(origin);
            queryableChannel = queryable.ForOrigin(origin);
            Assert.NotSame(processChannel, queryableChannel);
        }

        await Assert.ThrowsAsync<ObjectDisposedException>(() => processChannel.ConnectAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => queryableChannel.ConnectAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AddGrpcChannelPool_RejectsBlankPurposeWithoutRegistration(string purpose)
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(() =>
            builder.Object.AddGrpcChannelPool(purpose, GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Empty(services);
    }

    [Fact]
    public void AddGrpcChannelPool_RejectsDuplicatePurposeWithoutReplacingFactory()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);
        builder.Object.AddGrpcChannelPool("process", GrpcChannel.ForAddress);

        var failure = Assert.Throws<KaleidoConfigurationException>(() =>
            builder.Object.AddGrpcChannelPool("process", GrpcChannel.ForAddress));

        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration, failure.Code);
        Assert.Single(services);
    }
}

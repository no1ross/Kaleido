using Grpc.Net.Client;
using Kaleido.Exceptions;

namespace Kaleido.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcChannelPoolTests : SutFixture
{
    private static KaleidoGrpcChannelPool CreateSut(Func<Uri, GrpcChannel> factory) => new(factory);

    [Fact]
    public async Task ForOrigin_ConcurrentCallsReuseOneChannelPerOrigin()
    {
        var first = new Uri("https://first.example:443/");
        var second = new Uri("https://second.example:443/");
        using var sample = GrpcChannel.ForAddress(first);
        using var nondefault = GrpcChannel.ForAddress(new Uri("https://first.example:54321/"));
        Assert.Equal(first.Authority, sample.Target);
        Assert.Equal("first.example:54321", nondefault.Target);
        var calls = 0;
        using var pool = CreateSut(origin =>
        {
            Interlocked.Increment(ref calls);
            return GrpcChannel.ForAddress(origin);
        });

        var results = await Task.WhenAll(Enumerable.Range(0, 64)
            .Select(index => Task.Run(() => pool.ForOrigin(index % 2 == 0 ? first : second))));

        Assert.Equal(2, calls);
        Assert.All(results.Where((_, index) => index % 2 == 0), channel => Assert.Same(results[0], channel));
        Assert.All(results.Where((_, index) => index % 2 != 0), channel => Assert.Same(results[1], channel));
        Assert.NotSame(results[0], results[1]);
    }

    [Fact]
    public async Task Dispose_ShutsDownEveryChannelAndRejectsFurtherCalls()
    {
        var first = new Uri("https://first.example/");
        var second = new Uri("https://second.example/");
        using var pool = CreateSut(GrpcChannel.ForAddress);
        var firstChannel = pool.ForOrigin(first);
        var secondChannel = pool.ForOrigin(second);

        pool.Dispose();
        pool.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => firstChannel.ConnectAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => secondChannel.ConnectAsync());
        var failure = Assert.Throws<KaleidoConfigurationException>(() => pool.ForOrigin(first));
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Theory]
    [InlineData("https://other.example/")]
    [InlineData("https://trusted.example:5443/")]
    public async Task ForOrigin_RejectsAndDisposesAChannelForTheWrongHostOrPort(string target)
    {
        var origin = new Uri("https://trusted.example:443/");
        using var wrong = GrpcChannel.ForAddress(target);
        using var pool = CreateSut(_ => wrong);

        var failure = Assert.Throws<KaleidoConfigurationException>(() => pool.ForOrigin(origin));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wrong.ConnectAsync());
    }

    [Fact]
    public void ForOrigin_FactoryFailureDoesNotPoisonOrigin()
    {
        var origin = new Uri("https://first.example/");
        var calls = 0;
        using var pool = CreateSut(address =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("Factory unavailable");
            }

            return GrpcChannel.ForAddress(address);
        });

        Assert.Throws<InvalidOperationException>(() => pool.ForOrigin(origin));
        var channel = pool.ForOrigin(origin);
        Assert.Same(channel, pool.ForOrigin(origin));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void ForOrigin_NullFactoryResultDoesNotPoisonOrigin()
    {
        var origin = new Uri("https://first.example/");
        var factory = new Mock<Func<Uri, GrpcChannel>>();
        factory.SetupSequence(create => create(origin))
            .Returns(Mock.Of<Func<Uri, GrpcChannel>>()(origin))
            .Returns(() => GrpcChannel.ForAddress(origin));
        using var pool = CreateSut(factory.Object);

        var failure = Assert.Throws<KaleidoConfigurationException>(() => pool.ForOrigin(origin));
        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Same(pool.ForOrigin(origin), pool.ForOrigin(origin));
        factory.Verify(create => create(origin), Times.Exactly(2));
    }
}

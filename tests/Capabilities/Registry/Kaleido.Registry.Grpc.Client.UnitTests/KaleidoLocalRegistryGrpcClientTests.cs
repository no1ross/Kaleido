using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class KaleidoLocalRegistryGrpcClientTests : SutFixture
{
    private static KaleidoLocalRegistryGrpcClient CreateSut(GrpcChannel channel, ServiceReference target) => new(channel, target);

    [Fact]
    public void DirectReader_RequiresAPinnedServiceAndVersion()
    {
        using var channel = GrpcChannel.ForAddress("https://localhost");
        var invalid = new ServiceReference { Name = "clinic", Version = " " };

        var failure = Assert.Throws<KaleidoConfigurationException>(() => CreateSut(channel, invalid));

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
        Assert.Throws<ArgumentNullException>(() => CreateSut(null!, new ServiceReference { Name = "clinic", Version = "1" }));
        Assert.Throws<ArgumentNullException>(() => CreateSut(channel, null!));
    }

    [Fact]
    public async Task DirectReader_RespectsCancellationBeforeItStartsANetworkCall()
    {
        using var channel = GrpcChannel.ForAddress("https://localhost");
        using var sut = CreateSut(channel, new ServiceReference { Name = "clinic", Version = "1" });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.ReadAsync(cancellation.Token));
    }
}

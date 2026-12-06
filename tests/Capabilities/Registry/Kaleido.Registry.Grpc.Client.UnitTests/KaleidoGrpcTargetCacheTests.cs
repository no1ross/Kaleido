using Grpc.Net.Client;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcTargetCacheTests : SutFixture
{
    private static KaleidoGrpcTargetCache CreateSut() => new();

    [Fact]
    public void Dispose_ClosesOwnedTargetChannelsAndGates()
    {
        var sut = CreateSut();
        var channel = GrpcChannel.ForAddress("https://localhost");
        var entry = new KaleidoGrpcTargetCacheEntry { Channel = channel };
        Assert.True(sut.Entries.TryAdd("clinic/1", entry));

        sut.Dispose();

        Assert.Throws<ObjectDisposedException>(entry.Gate.Wait);
    }
}

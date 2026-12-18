namespace Kaleido.Transport.Contracts.UnitTests;

public sealed class KaleidoHttpTransportOptionsTests : Kaleido.UnitTests.SutFixture<KaleidoHttpTransportOptions>
{
    protected override KaleidoHttpTransportOptions CreateSut() => new();

    [Fact]
    public void DefaultRequiresHttpsEvenWithoutHostConfiguration()
    {
        Assert.Equal(KaleidoHttpTransport.RequireHttps, Sut.Transport);
    }
}

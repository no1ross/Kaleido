namespace Kaleido.Registry.Router.UnitTests;

public sealed class ProxyConfigTests : SutFixture
{
    private static ProxyConfig CreateSut() => new([], []);

    [Fact]
    public void Signal_InvalidatesOnlyThisSnapshot()
    {
        using var sut = CreateSut();
        Assert.Empty(sut.Routes);
        Assert.Empty(sut.Clusters);
        Assert.False(sut.ChangeToken.HasChanged);

        sut.Signal();

        Assert.True(sut.ChangeToken.HasChanged);
        Assert.NotEmpty(sut.RevisionId);
    }
}

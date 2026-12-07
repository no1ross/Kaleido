using Kaleido.Exceptions;

namespace Kaleido.Hosting.Grpc.UnitTests;

public sealed class KaleidoGrpcHostingSelectionTests : SutFixture
{
    private static KaleidoGrpcHostingSelection CreateSut() => new(process: true, queryable: false);

    [Fact]
    public void MarkMapped_RefusesADuplicateGrpcEndpointComposition()
    {
        var selection = CreateSut();

        selection.MarkMapped();

        Assert.True(selection.Process);
        Assert.False(selection.Queryable);
        Assert.Equal(ConfigurationErrorCodes.DuplicateRegistration,
            Assert.Throws<KaleidoConfigurationException>(selection.MarkMapped).Code);
    }
}

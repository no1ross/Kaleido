using Kaleido.Exceptions;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class KaleidoProcessGrpcOptionsTests : SutFixture<KaleidoProcessGrpcOptions>
{
    protected override KaleidoProcessGrpcOptions CreateSut() => new();

    [Fact]
    public void Validate_RequiresUnknownOutcomeRetentionBeyondTheAdmissionLease()
    {
        KaleidoProcessGrpcOptions.Validate(Sut);
        var invalid = Sut with { IdempotencyUnknownOutcomeRetention = TimeSpan.FromSeconds(1) };

        Assert.Throws<KaleidoConfigurationException>(() => KaleidoProcessGrpcOptions.Validate(invalid));
    }
}

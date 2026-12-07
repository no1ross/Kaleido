using Google.Protobuf;
using Kaleido.Exceptions;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcInputMapperTests : SutFixture
{
    private readonly Mock<IProcessorStepRegistry> registry = new();

    private ProcessGrpcInputMapper CreateSut() => new(registry.Object);

    [Fact]
    public void FromWire_RejectsInvalidProcessIdsAndUnnamedStepsBeforeExecution()
    {
        var id = Assert.Throws<KaleidoValidationException>(() => CreateSut().FromWire(
            new ProcessExecuteRequestV1 { ProcessId = "invalid" }));
        var request = new ProcessExecuteRequestV1();
        request.Steps.Add(new ProcessStepInputV1 { StepName = "", InputJson = ByteString.CopyFromUtf8("{}") });
        var name = Assert.Throws<KaleidoValidationException>(() => CreateSut().FromWire(request));

        Assert.Equal(ProcessorErrorCodes.InvalidRequest, id.Code);
        Assert.Equal(ProcessorErrorCodes.InvalidRequest, name.Code);
        registry.VerifyNoOtherCalls();
    }

    [Fact]
    public void FromWire_DoesNotInventAnUnknownStepType()
    {
        var request = new ProcessExecuteRequestV1();
        request.Steps.Add(new ProcessStepInputV1 { StepName = "Unknown", InputJson = ByteString.CopyFromUtf8("{}") });

        var failure = Assert.Throws<KaleidoValidationException>(() => CreateSut().FromWire(request));

        Assert.Equal(ProcessorErrorCodes.UnknownStep, failure.Code);
    }
}

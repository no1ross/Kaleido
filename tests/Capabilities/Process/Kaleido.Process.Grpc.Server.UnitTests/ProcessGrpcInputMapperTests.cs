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

    [Theory]
    [InlineData("", false)]
    [InlineData("{broken", false)]
    [InlineData("null", false)]
    [InlineData("{}", true)]
    public void FromWire_RequiresBoundedValidTypedInput(string json, bool oversized)
    {
        registry.Setup(x => x.Find("Intake"))
            .Returns(new ProcessStepRegistration(typeof(IntakeStep), null, typeof(object)));
        var request = new ProcessExecuteRequestV1();
        request.Steps.Add(new ProcessStepInputV1
        {
            StepName = "Intake",
            InputJson = ByteString.CopyFromUtf8(oversized ? new string(' ', 65_537) : json),
        });

        var failure = Assert.Throws<KaleidoValidationException>(() => CreateSut().FromWire(request));

        Assert.Equal(ProcessorErrorCodes.InvalidRequest, failure.Code);
        registry.Verify(x => x.Find("Intake"), Times.Once);
    }

    private sealed record IntakeStep : IProcessStep;

    [Fact]
    public void FromWire_PreservesAValidProcessIdAndTypedStep()
    {
        var id = Guid.NewGuid();
        registry.Setup(x => x.Find("Intake"))
            .Returns(new ProcessStepRegistration(typeof(IntakeStep), null, typeof(object)));
        var request = new ProcessExecuteRequestV1 { ProcessId = id.ToString("D") };
        request.Steps.Add(new ProcessStepInputV1 { StepName = "Intake", InputJson = ByteString.CopyFromUtf8("{}") });

        var mapped = CreateSut().FromWire(request);

        Assert.Equal(id, mapped.ProcessId);
        Assert.IsType<IntakeStep>(mapped.Processor.Steps["Intake"]);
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

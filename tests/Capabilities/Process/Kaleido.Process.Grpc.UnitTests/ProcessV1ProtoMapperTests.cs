using System.Text.Json;
using Google.Protobuf;
using Kaleido.Observability;
using W = Kaleido.Process.Grpc.V1;

namespace Kaleido.Process.Grpc.UnitTests;

public sealed class ProcessV1ProtoMapperTests : SutFixture
{
    private static ProcessV1ProtoMapper CreateSut() => new();

    [Fact]
    public void ProcessResult_UsesTypedMessagesAndOnlyDynamicResultJsonBytes()
    {
        var source = new ProcessResult
        {
            ProcessId = Guid.Parse("d49eb6aa-6a8a-4916-adb3-802616fdd089"),
            ServiceVersion = "1",
            State = ProcessExecutionState.AwaitingInformation,
            RequiredStep = "AnswerQuestions",
            RequiredInformationRequest = new InformationRequest
            {
                InformationRequestId = "questions",
                ExchangeId = "exchange-1",
                Items = [new InformationItem
                {
                    Id = "choice",
                    Text = "Which option?",
                    Type = InformationItemType.Choice,
                    Options = [new InformationOption { Value = "a", Display = "A" }],
                    ProposedAnswers = [new InformationAnswer { Value = "a" }],
                    EnableWhen = [new InformationCondition { Question = "before", Operator = InformationConditionOperator.Exists, Answer = "true" }],
                }],
            },
            AvailableSteps = ["AnswerQuestions"],
            Steps = [new ProcessStepResult
            {
                StepName = "ReviewOrderStep",
                CandidateStatus = StepCandidateStatus.Built,
                IncludedInExecutionPlan = true,
                ExecutionStatus = StepExecutionStatus.Completed,
                Response = new { Code = "ok" },
                RuntimeMessages = [StepProcessingMessage.Information("planned", "accepted")],
                BusinessMessages = [new ProcessMessage { Code = "accepted", Type = MessageType.Information, Message = "Done" }],
            }],
        };
        var mapper = CreateSut();
        var wire = mapper.ToWire(source);

        var decoded = mapper.FromWire(W.ProcessResultV1.Parser.ParseFrom(wire.ToByteArray()));

        Assert.True(wire.HasServiceVersion);
        Assert.Equal("questions", wire.RequiredInformationRequest.InformationRequestId);
        Assert.Equal("ok", JsonDocument.Parse(Assert.Single(wire.Steps).ResponseJson.Memory).RootElement.GetProperty("code").GetString());
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(source, JsonSerializerOptions.Web),
            JsonSerializer.SerializeToElement(decoded, JsonSerializerOptions.Web)));
    }

    [Fact]
    public void ProcessResult_PreservesPinnedHandoffTargetAndNotice()
    {
        var source = new ProcessResult
        {
            ProcessId = Guid.NewGuid(),
            ServiceVersion = "1",
            State = ProcessExecutionState.HandOff,
            TargetProcessorName = "radiology",
            TargetProcessorVersion = "2",
            Notice = new KaleidoNotice(ProcessorErrorCodes.NotPermitted, "Continuation requires a different caller."),
        };
        var mapper = CreateSut();

        var wire = mapper.ToWire(source);
        var restored = mapper.FromWire(W.ProcessResultV1.Parser.ParseFrom(wire.ToByteArray()));

        Assert.Equal("radiology", wire.TargetProcessorName);
        Assert.Equal("2", wire.TargetProcessorVersion);
        Assert.Equal(source.Notice, restored.Notice);
        Assert.Equal(source.TargetProcessorName, restored.TargetProcessorName);
        Assert.Equal(source.TargetProcessorVersion, restored.TargetProcessorVersion);
    }

    [Fact]
    public void ProcessStateSnapshot_PreservesPendingInformationAndCallerVisibilityNotice()
    {
        var source = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            ServiceVersion = "1",
            State = ProcessExecutionState.AwaitingInformation,
            CreatedUtc = DateTimeOffset.UnixEpoch,
            UpdatedUtc = DateTimeOffset.UnixEpoch,
            RequiredStep = "AnswerQuestions",
            RequiredInformationRequest = new InformationRequest
            {
                InformationRequestId = "questions",
                ExchangeId = "exchange-1",
                Items = [new InformationItem { Id = "answer", Text = "What happened?", Type = InformationItemType.Text }],
            },
            Notice = new KaleidoNotice(ProcessorErrorCodes.NotPermitted, "A hidden step was removed from the available list."),
        };
        var mapper = CreateSut();

        var wire = mapper.ToWire(source);
        var restored = mapper.FromWire(W.ProcessStateSnapshotV1.Parser.ParseFrom(wire.ToByteArray()));

        Assert.Equal("1", wire.ServiceVersion);
        Assert.Equal("AnswerQuestions", wire.RequiredStep);
        Assert.Equal("questions", restored.RequiredInformationRequest?.InformationRequestId);
        Assert.Equal(source.Notice, restored.Notice);
    }

    [Fact]
    public void ProcessStateSnapshot_PreservesPinnedHandoffAndCallerTimes()
    {
        var identity = new KaleidoCaller { Name = "Alice", Id = "user-1" };
        var source = new ProcessStateSnapshot
        {
            ProcessId = Guid.Parse("d49eb6aa-6a8a-4916-adb3-802616fdd089"),
            ServiceName = "clinic",
            State = ProcessExecutionState.HandOff,
            TargetProcessorName = "target",
            TargetProcessorVersion = "2",
            CreatedUtc = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(-5)),
            UpdatedUtc = new DateTimeOffset(2026, 12, 5, 13, 0, 0, TimeSpan.FromHours(-5)),
            CreatedBy = identity,
            UpdatedBy = identity,
            Steps = [new ProcessStateStep { StepName = "ReviewOrderStep", Status = StepExecutionStatus.Completed,
                FirstExecuted = new DateTimeOffset(2026, 12, 5, 12, 30, 0, TimeSpan.FromHours(-5)), StartedBy = identity }],
        };
        var mapper = CreateSut();

        var decoded = mapper.FromWire(W.ProcessStateSnapshotV1.Parser.ParseFrom(mapper.ToWire(source).ToByteArray()));

        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(source, JsonSerializerOptions.Web),
            JsonSerializer.SerializeToElement(decoded, JsonSerializerOptions.Web)));
        Assert.Equal(source.CreatedUtc.Offset, decoded.CreatedUtc.Offset);
        Assert.Null(decoded.ServiceVersion);
    }
}

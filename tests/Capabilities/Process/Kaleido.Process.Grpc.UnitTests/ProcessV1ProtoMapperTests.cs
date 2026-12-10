using System.Text.Json;
using Google.Protobuf;
using Kaleido.Exceptions;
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

    [Fact]
    public void ProcessResult_AbsentOptionalFieldsAndUnexecutedStepRemainAbsentAfterWireRoundtrip()
    {
        var source = new ProcessResult
        {
            ProcessId = Guid.NewGuid(),
            State = ProcessExecutionState.AwaitingStepSelection,
            AvailableSteps = ["Review"],
            Steps = [new ProcessStepResult
            {
                StepName = "Review",
                CandidateStatus = StepCandidateStatus.Invalid,
                IncludedInExecutionPlan = false,
                ExecutionStatus = StepExecutionStatus.Pending,
            }],
        };
        var mapper = CreateSut();

        var wire = W.ProcessResultV1.Parser.ParseFrom(mapper.ToWire(source).ToByteArray());
        var restored = mapper.FromWire(wire);

        Assert.False(wire.HasServiceVersion);
        Assert.False(wire.HasRequiredStep);
        Assert.Null(wire.RequiredInformationRequest);
        Assert.False(wire.HasTargetProcessorName);
        Assert.False(wire.HasTargetProcessorVersion);
        Assert.Null(wire.Notice);
        Assert.False(Assert.Single(wire.Steps).HasResponseJson);
        Assert.Null(restored.ServiceVersion);
        Assert.Null(restored.RequiredStep);
        Assert.Null(restored.RequiredInformationRequest);
        Assert.Null(restored.TargetProcessorName);
        Assert.Null(restored.TargetProcessorVersion);
        Assert.Null(restored.Notice);
        Assert.Equal("Review", Assert.Single(restored.AvailableSteps));
        var step = Assert.Single(restored.Steps);
        Assert.False(step.IncludedInExecutionPlan);
        Assert.Null(step.Response);
        Assert.Equal(StepCandidateStatus.Invalid, step.CandidateStatus);
        Assert.Equal(StepExecutionStatus.Pending, step.ExecutionStatus);
        Assert.Empty(step.RuntimeMessages);
        Assert.Empty(step.BusinessMessages);
    }

    [Fact]
    public void ProcessStateSnapshot_AbsentOptionalFieldsAndUnexecutedStepRemainAbsentAfterWireRoundtrip()
    {
        var source = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            State = ProcessExecutionState.AwaitingStepSelection,
            CreatedUtc = DateTimeOffset.UnixEpoch,
            UpdatedUtc = DateTimeOffset.UnixEpoch,
            AvailableSteps = ["Review"],
            Steps = [new ProcessStateStep { StepName = "Review", Status = StepExecutionStatus.Pending }],
        };
        var mapper = CreateSut();

        var wire = W.ProcessStateSnapshotV1.Parser.ParseFrom(mapper.ToWire(source).ToByteArray());
        var restored = mapper.FromWire(wire);

        Assert.False(wire.HasServiceVersion);
        Assert.False(wire.HasRequiredStep);
        Assert.Null(wire.RequiredInformationRequest);
        Assert.False(wire.HasTargetProcessorName);
        Assert.False(wire.HasTargetProcessorVersion);
        Assert.Null(wire.Notice);
        Assert.Null(wire.CreatedBy);
        Assert.Null(wire.UpdatedBy);
        var wireStep = Assert.Single(wire.Steps);
        Assert.False(wireStep.HasFirstExecuted);
        Assert.Null(wireStep.StartedBy);
        Assert.False(wireStep.HasLastExecuted);
        Assert.Null(wireStep.LastUpdatedBy);
        Assert.Null(restored.ServiceVersion);
        Assert.Null(restored.RequiredStep);
        Assert.Null(restored.RequiredInformationRequest);
        Assert.Null(restored.TargetProcessorName);
        Assert.Null(restored.TargetProcessorVersion);
        Assert.Null(restored.Notice);
        Assert.Null(restored.CreatedBy);
        Assert.Null(restored.UpdatedBy);
        Assert.Equal("Review", Assert.Single(restored.AvailableSteps));
        var step = Assert.Single(restored.Steps);
        Assert.Null(step.FirstExecuted);
        Assert.Null(step.StartedBy);
        Assert.Null(step.LastExecuted);
        Assert.Null(step.LastUpdatedBy);
    }

    [Fact]
    public void ProcessStateSnapshot_PreservesOptionalHandoffAndLastExecutionEvidence()
    {
        var source = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            ServiceVersion = "1",
            State = ProcessExecutionState.HandOff,
            TargetProcessorName = "radiology",
            TargetProcessorVersion = "2",
            CreatedUtc = DateTimeOffset.UnixEpoch,
            UpdatedUtc = DateTimeOffset.UnixEpoch.AddMinutes(1),
            CreatedBy = new KaleidoCaller { Name = "Alice" },
            UpdatedBy = new KaleidoCaller { Id = "user-2" },
            Steps = [new ProcessStateStep
            {
                StepName = "Review",
                Status = StepExecutionStatus.Completed,
                LastExecuted = DateTimeOffset.UnixEpoch.AddMinutes(1),
                LastUpdatedBy = new KaleidoCaller { Id = "user-2" },
            }],
        };
        var mapper = CreateSut();

        var wire = W.ProcessStateSnapshotV1.Parser.ParseFrom(mapper.ToWire(source).ToByteArray());
        var restored = mapper.FromWire(wire);

        Assert.True(wire.CreatedBy.HasName);
        Assert.False(wire.CreatedBy.HasId);
        Assert.False(wire.UpdatedBy.HasName);
        Assert.True(wire.UpdatedBy.HasId);
        Assert.True(Assert.Single(wire.Steps).HasLastExecuted);
        Assert.Equal(source.TargetProcessorName, restored.TargetProcessorName);
        Assert.Equal(source.TargetProcessorVersion, restored.TargetProcessorVersion);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(source, JsonSerializerOptions.Web),
            JsonSerializer.SerializeToElement(restored, JsonSerializerOptions.Web)));
    }

    [Fact]
    public void RequiredInformation_PreservesNestedItemsAndOptionalQuestionMetadata()
    {
        var request = new InformationRequest
        {
            InformationRequestId = "assessment",
            ExchangeId = "exchange-2",
            Title = "Assessment",
            Items = [new InformationItem
            {
                Id = "group",
                Text = "Details",
                Type = InformationItemType.Group,
                Items = [new InformationItem
                {
                    Id = "choice",
                    Text = "Which options?",
                    Type = InformationItemType.Choice,
                    Repeats = true,
                    EnableBehavior = InformationEnableBehavior.Any,
                    Options = [new InformationOption { Value = "a" }, new InformationOption { Value = "b", Display = "Option B" }],
                    ProposedAnswers = [new InformationAnswer { Value = "b" }],
                    EnableWhen = [
                        new InformationCondition { Question = "previous", Operator = InformationConditionOperator.Exists },
                        new InformationCondition { Question = "other", Operator = InformationConditionOperator.Equals, Answer = "yes" },
                    ],
                }],
            }],
        };
        var source = new ProcessResult
        {
            ProcessId = Guid.NewGuid(),
            State = ProcessExecutionState.AwaitingInformation,
            RequiredStep = "AnswerQuestions",
            RequiredInformationRequest = request,
        };
        var mapper = CreateSut();

        var wire = W.ProcessResultV1.Parser.ParseFrom(mapper.ToWire(source).ToByteArray());
        var restored = mapper.FromWire(wire);

        Assert.True(wire.RequiredInformationRequest.HasTitle);
        var item = Assert.Single(Assert.Single(wire.RequiredInformationRequest.Items).Items);
        Assert.True(item.Repeats);
        Assert.False(item.Options[0].HasDisplay);
        Assert.True(item.Options[1].HasDisplay);
        Assert.False(item.EnableWhen[0].HasAnswer);
        Assert.True(item.EnableWhen[1].HasAnswer);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(request, JsonSerializerOptions.Web),
            JsonSerializer.SerializeToElement(restored.RequiredInformationRequest, JsonSerializerOptions.Web)));
    }

    [Fact]
    public void RequiredInformation_AbsentTitleRemainsAbsentOnStateRead()
    {
        var source = new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            State = ProcessExecutionState.AwaitingInformation,
            RequiredStep = "AnswerQuestions",
            RequiredInformationRequest = new InformationRequest { InformationRequestId = "assessment", ExchangeId = "exchange-2" },
            CreatedUtc = DateTimeOffset.UnixEpoch,
            UpdatedUtc = DateTimeOffset.UnixEpoch,
        };
        var mapper = CreateSut();

        var wire = W.ProcessStateSnapshotV1.Parser.ParseFrom(mapper.ToWire(source).ToByteArray());
        var restored = mapper.FromWire(wire);

        Assert.False(wire.RequiredInformationRequest.HasTitle);
        Assert.Null(restored.RequiredInformationRequest?.Title);
        Assert.Equal("exchange-2", restored.RequiredInformationRequest?.ExchangeId);
        Assert.Empty(restored.RequiredInformationRequest?.Items ?? []);
    }

    [Fact]
    public void ProcessResult_RejectsStepResponseLargerThanDynamicValueLimit()
    {
        var source = new ProcessResult
        {
            ProcessId = Guid.NewGuid(),
            State = ProcessExecutionState.Complete,
            Steps = [new ProcessStepResult
            {
                StepName = "Export",
                CandidateStatus = StepCandidateStatus.Built,
                IncludedInExecutionPlan = true,
                ExecutionStatus = StepExecutionStatus.Completed,
                Response = new string('x', 65_536),
            }],
        };

        var exception = Assert.Throws<KaleidoFrameworkException>(() => CreateSut().ToWire(source));
        Assert.Equal(FrameworkErrorCodes.InvalidHandlerResult, exception.Code);
    }

    [Theory]
    [InlineData("process-state", "999")]
    [InlineData("process-state", "awaitingInformation")]
    [InlineData("candidate-status", "999")]
    [InlineData("candidate-status", "NotAStatus")]
    [InlineData("execution-status", "-1")]
    [InlineData("runtime-message-type", "999")]
    [InlineData("business-message-type", "NotAType")]
    [InlineData("information-item-type", "999")]
    [InlineData("information-enable-behavior", "999")]
    [InlineData("information-condition-operator", "999")]
    public void ProcessResult_RejectsUnknownTypedWireValues(string field, string value)
    {
        var wire = CreateSut().ToWire(new ProcessResult
        {
            ProcessId = Guid.NewGuid(),
            State = ProcessExecutionState.AwaitingInformation,
            RequiredInformationRequest = new InformationRequest
            {
                InformationRequestId = "questions",
                Items = [new InformationItem
                {
                    Id = "choice", Text = "Choice?", Type = InformationItemType.Choice,
                    EnableWhen = [new InformationCondition { Question = "earlier", Operator = InformationConditionOperator.Exists }],
                }],
            },
            Steps = [new ProcessStepResult
            {
                StepName = "Answer", CandidateStatus = StepCandidateStatus.Built,
                IncludedInExecutionPlan = true, ExecutionStatus = StepExecutionStatus.Completed,
                RuntimeMessages = [StepProcessingMessage.Information("planned", "accepted")],
                BusinessMessages = [new ProcessMessage { Code = "accepted", Type = MessageType.Information, Message = "Done" }],
            }],
        });
        switch (field)
        {
            case "process-state": wire.State = value; break;
            case "candidate-status": wire.Steps[0].CandidateStatus = value; break;
            case "execution-status": wire.Steps[0].ExecutionStatus = value; break;
            case "runtime-message-type": wire.Steps[0].RuntimeMessages[0].Type = value; break;
            case "business-message-type": wire.Steps[0].BusinessMessages[0].Type = value; break;
            case "information-item-type": wire.RequiredInformationRequest.Items[0].Type = value; break;
            case "information-enable-behavior": wire.RequiredInformationRequest.Items[0].EnableBehavior = value; break;
            case "information-condition-operator": wire.RequiredInformationRequest.Items[0].EnableWhen[0].Operator = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }

        var exception = Assert.Throws<KaleidoFrameworkException>(() => CreateSut().FromWire(wire));
        Assert.Equal(FrameworkErrorCodes.TypeMismatch, exception.Code);
    }

    [Theory]
    [InlineData("process-state", "999")]
    [InlineData("process-state", "handOff")]
    [InlineData("step-status", "999")]
    [InlineData("step-status", "NotAStatus")]
    public void ProcessStateSnapshot_RejectsUnknownTypedWireValues(string field, string value)
    {
        var wire = CreateSut().ToWire(new ProcessStateSnapshot
        {
            ProcessId = Guid.NewGuid(),
            ServiceName = "clinic",
            State = ProcessExecutionState.HandOff,
            CreatedUtc = DateTimeOffset.UnixEpoch,
            UpdatedUtc = DateTimeOffset.UnixEpoch,
            Steps = [new ProcessStateStep { StepName = "Review", Status = StepExecutionStatus.Completed }],
        });
        if (field == "process-state")
        {
            wire.State = value;
        }
        else
        {
            wire.Steps[0].Status = value;
        }

        var exception = Assert.Throws<KaleidoFrameworkException>(() => CreateSut().FromWire(wire));
        Assert.Equal(FrameworkErrorCodes.TypeMismatch, exception.Code);
    }
}

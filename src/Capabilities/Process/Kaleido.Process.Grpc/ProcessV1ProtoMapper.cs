using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using Kaleido.Exceptions;
using Kaleido.Observability;
using W = Kaleido.Process.Grpc.V1;

namespace Kaleido.Process.Grpc;

internal interface IProcessV1ProtoMapper
{
    W.ProcessResultV1 ToWire(ProcessResult source);

    ProcessResult FromWire(W.ProcessResultV1 source);

    W.ProcessStateSnapshotV1 ToWire(ProcessStateSnapshot source);

    ProcessStateSnapshot FromWire(W.ProcessStateSnapshotV1 source);
}

internal sealed class ProcessV1ProtoMapper : IProcessV1ProtoMapper
{
    private const int MaxDynamicValueBytes = 65_536;

    public W.ProcessResultV1 ToWire(ProcessResult source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.ProcessResultV1
        {
            ProcessId = source.ProcessId.ToString("D"),
            State = source.State.ToString(),
        };
        if (source.ServiceVersion is { } version)
        {
            result.ServiceVersion = version;
        }
        if (source.RequiredStep is { } step)
        {
            result.RequiredStep = step;
        }
        if (source.RequiredInformationRequest is { } information)
        {
            result.RequiredInformationRequest = ToWire(information);
        }
        if (source.TargetProcessorName is { } target)
        {
            result.TargetProcessorName = target;
        }
        if (source.TargetProcessorVersion is { } targetVersion)
        {
            result.TargetProcessorVersion = targetVersion;
        }
        if (source.Notice is { } notice)
        {
            result.Notice = ToWire(notice);
        }
        result.AvailableSteps.Add(source.AvailableSteps);
        result.Steps.Add(source.Steps.Select(ToWire));
        return result;
    }

    public ProcessResult FromWire(W.ProcessResultV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ProcessResult
        {
            ProcessId = Guid.Parse(source.ProcessId),
            ServiceVersion = source.HasServiceVersion ? source.ServiceVersion : null,
            State = Parse<ProcessExecutionState>(source.State),
            RequiredStep = source.HasRequiredStep ? source.RequiredStep : null,
            RequiredInformationRequest = source.RequiredInformationRequest is null ? null : FromWire(source.RequiredInformationRequest),
            TargetProcessorName = source.HasTargetProcessorName ? source.TargetProcessorName : null,
            TargetProcessorVersion = source.HasTargetProcessorVersion ? source.TargetProcessorVersion : null,
            Notice = source.Notice is null ? null : FromWire(source.Notice),
            AvailableSteps = [.. source.AvailableSteps],
            Steps = [.. source.Steps.Select(FromWire)],
        };
    }

    public W.ProcessStateSnapshotV1 ToWire(ProcessStateSnapshot source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new W.ProcessStateSnapshotV1
        {
            ProcessId = source.ProcessId.ToString("D"),
            ServiceName = source.ServiceName,
            State = source.State.ToString(),
            CreatedUtc = Date(source.CreatedUtc),
            UpdatedUtc = Date(source.UpdatedUtc),
        };
        if (source.ServiceVersion is { } version)
        {
            result.ServiceVersion = version;
        }
        if (source.RequiredStep is { } step)
        {
            result.RequiredStep = step;
        }
        if (source.RequiredInformationRequest is { } information)
        {
            result.RequiredInformationRequest = ToWire(information);
        }
        if (source.TargetProcessorName is { } target)
        {
            result.TargetProcessorName = target;
        }
        if (source.TargetProcessorVersion is { } targetVersion)
        {
            result.TargetProcessorVersion = targetVersion;
        }
        if (source.Notice is { } notice)
        {
            result.Notice = ToWire(notice);
        }
        if (source.CreatedBy is { } createdBy)
        {
            result.CreatedBy = ToWire(createdBy);
        }

        if (source.UpdatedBy is { } updatedBy)
        {
            result.UpdatedBy = ToWire(updatedBy);
        }
        result.AvailableSteps.Add(source.AvailableSteps);
        result.Steps.Add(source.Steps.Select(ToWire));
        return result;
    }

    public ProcessStateSnapshot FromWire(W.ProcessStateSnapshotV1 source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ProcessStateSnapshot
        {
            ProcessId = Guid.Parse(source.ProcessId),
            ServiceName = source.ServiceName,
            ServiceVersion = source.HasServiceVersion ? source.ServiceVersion : null,
            State = Parse<ProcessExecutionState>(source.State),
            RequiredStep = source.HasRequiredStep ? source.RequiredStep : null,
            RequiredInformationRequest = source.RequiredInformationRequest is null ? null : FromWire(source.RequiredInformationRequest),
            TargetProcessorName = source.HasTargetProcessorName ? source.TargetProcessorName : null,
            TargetProcessorVersion = source.HasTargetProcessorVersion ? source.TargetProcessorVersion : null,
            AvailableSteps = [.. source.AvailableSteps],
            Notice = source.Notice is null ? null : FromWire(source.Notice),
            Steps = [.. source.Steps.Select(FromWire)],
            CreatedUtc = ParseDate(source.CreatedUtc),
            UpdatedUtc = ParseDate(source.UpdatedUtc),
            CreatedBy = source.CreatedBy is null ? null : FromWire(source.CreatedBy),
            UpdatedBy = source.UpdatedBy is null ? null : FromWire(source.UpdatedBy),
        };
    }

    private static W.ProcessStepResultV1 ToWire(ProcessStepResult source)
    {
        var result = new W.ProcessStepResultV1
        {
            StepName = source.StepName,
            CandidateStatus = source.CandidateStatus.ToString(),
            IncludedInExecutionPlan = source.IncludedInExecutionPlan,
            ExecutionStatus = source.ExecutionStatus.ToString(),
        };
        if (source.Response is { } response)
        {
            result.ResponseJson = ByteString.CopyFrom(Bounded(response));
        }
        result.RuntimeMessages.Add(source.RuntimeMessages.Select(ToWire));
        result.BusinessMessages.Add(source.BusinessMessages.Select(ToWire));
        return result;
    }

    private static ProcessStepResult FromWire(W.ProcessStepResultV1 source) => new()
    {
        StepName = source.StepName,
        CandidateStatus = Parse<StepCandidateStatus>(source.CandidateStatus),
        IncludedInExecutionPlan = source.IncludedInExecutionPlan,
        Response = source.HasResponseJson ? JsonSerializer.Deserialize<JsonElement>(source.ResponseJson.Span) : null,
        ExecutionStatus = Parse<StepExecutionStatus>(source.ExecutionStatus),
        RuntimeMessages = [.. source.RuntimeMessages.Select(FromRuntimeMessage)],
        BusinessMessages = [.. source.BusinessMessages.Select(FromBusinessMessage)],
    };

    private static W.ProcessMessageV1 ToWire(StepProcessingMessage source) => new()
    {
        Code = source.Code,
        Type = source.Type.ToString(),
        Message = source.Message,
    };

    private static W.ProcessMessageV1 ToWire(ProcessMessage source) => new()
    {
        Code = source.Code,
        Type = source.Type.ToString(),
        Message = source.Message,
    };

    private static StepProcessingMessage FromRuntimeMessage(W.ProcessMessageV1 source) => new()
    {
        Code = source.Code,
        Type = Parse<MessageType>(source.Type),
        Message = source.Message,
    };

    private static ProcessMessage FromBusinessMessage(W.ProcessMessageV1 source) => new()
    {
        Code = source.Code,
        Type = Parse<MessageType>(source.Type),
        Message = source.Message,
    };

    private static W.ProcessNoticeV1 ToWire(KaleidoNotice source) => new() { Code = source.Code, Message = source.Message };

    private static KaleidoNotice FromWire(W.ProcessNoticeV1 source) => new(source.Code, source.Message);

    private static W.ProcessCallerV1 ToWire(KaleidoCaller source)
    {
        var result = new W.ProcessCallerV1();
        if (source.Name is { } name)
        {
            result.Name = name;
        }

        if (source.Id is { } id)
        {
            result.Id = id;
        }
        return result;
    }

    private static KaleidoCaller FromWire(W.ProcessCallerV1 source) => new()
    {
        Name = source.HasName ? source.Name : null,
        Id = source.HasId ? source.Id : null,
    };

    private static W.ProcessStateStepV1 ToWire(ProcessStateStep source)
    {
        var result = new W.ProcessStateStepV1 { StepName = source.StepName, Status = source.Status.ToString() };
        if (source.FirstExecuted is { } first)
        {
            result.FirstExecuted = Date(first);
        }

        if (source.StartedBy is { } startedBy)
        {
            result.StartedBy = ToWire(startedBy);
        }

        if (source.LastExecuted is { } last)
        {
            result.LastExecuted = Date(last);
        }

        if (source.LastUpdatedBy is { } updatedBy)
        {
            result.LastUpdatedBy = ToWire(updatedBy);
        }
        return result;
    }

    private static ProcessStateStep FromWire(W.ProcessStateStepV1 source) => new()
    {
        StepName = source.StepName,
        Status = Parse<StepExecutionStatus>(source.Status),
        FirstExecuted = source.HasFirstExecuted ? ParseDate(source.FirstExecuted) : null,
        StartedBy = source.StartedBy is null ? null : FromWire(source.StartedBy),
        LastExecuted = source.HasLastExecuted ? ParseDate(source.LastExecuted) : null,
        LastUpdatedBy = source.LastUpdatedBy is null ? null : FromWire(source.LastUpdatedBy),
    };

    private static W.InformationRequestV1 ToWire(InformationRequest source)
    {
        var result = new W.InformationRequestV1
        {
            InformationRequestId = source.InformationRequestId,
            ExchangeId = source.ExchangeId,
        };
        if (source.Title is { } title)
        {
            result.Title = title;
        }
        result.Items.Add(source.Items.Select(ToWire));
        return result;
    }

    private static InformationRequest FromWire(W.InformationRequestV1 source) => new()
    {
        InformationRequestId = source.InformationRequestId,
        ExchangeId = source.ExchangeId,
        Title = source.HasTitle ? source.Title : null,
        Items = [.. source.Items.Select(FromWire)],
    };

    private static W.InformationItemV1 ToWire(InformationItem source)
    {
        var result = new W.InformationItemV1
        {
            Id = source.Id,
            Text = source.Text,
            Type = source.Type.ToString(),
            Repeats = source.Repeats,
            EnableBehavior = source.EnableBehavior.ToString(),
        };
        result.Options.Add(source.Options.Select(ToWire));
        result.Items.Add(source.Items.Select(ToWire));
        result.ProposedAnswers.Add(source.ProposedAnswers.Select(ToWire));
        result.EnableWhen.Add(source.EnableWhen.Select(ToWire));
        return result;
    }

    private static InformationItem FromWire(W.InformationItemV1 source) => new()
    {
        Id = source.Id,
        Text = source.Text,
        Type = Parse<InformationItemType>(source.Type),
        Repeats = source.Repeats,
        Options = [.. source.Options.Select(FromWire)],
        Items = [.. source.Items.Select(FromWire)],
        ProposedAnswers = [.. source.ProposedAnswers.Select(FromWire)],
        EnableWhen = [.. source.EnableWhen.Select(FromWire)],
        EnableBehavior = Parse<InformationEnableBehavior>(source.EnableBehavior),
    };

    private static W.InformationOptionV1 ToWire(InformationOption source)
    {
        var result = new W.InformationOptionV1 { Value = source.Value };
        if (source.Display is { } display)
        {
            result.Display = display;
        }
        return result;
    }

    private static InformationOption FromWire(W.InformationOptionV1 source) => new()
    {
        Value = source.Value,
        Display = source.HasDisplay ? source.Display : null,
    };

    private static W.InformationAnswerV1 ToWire(InformationAnswer source) => new() { Value = source.Value };

    private static InformationAnswer FromWire(W.InformationAnswerV1 source) => new() { Value = source.Value };

    private static W.InformationConditionV1 ToWire(InformationCondition source)
    {
        var result = new W.InformationConditionV1 { Question = source.Question, Operator = source.Operator.ToString() };
        if (source.Answer is { } answer)
        {
            result.Answer = answer;
        }
        return result;
    }

    private static InformationCondition FromWire(W.InformationConditionV1 source) => new()
    {
        Question = source.Question,
        Operator = Parse<InformationConditionOperator>(source.Operator),
        Answer = source.HasAnswer ? source.Answer : null,
    };

    private static byte[] Bounded(object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, ProcessGrpcJsonOptions.Options);
        return bytes.Length <= MaxDynamicValueBytes ? bytes : throw new KaleidoFrameworkException(
            FrameworkErrorCodes.InvalidHandlerResult, "A Process gRPC step result exceeds the dynamic-value limit.");
    }

    private static string Date(DateTimeOffset date) => date.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseDate(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static TEnum Parse<TEnum>(string value) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(value, ignoreCase: false, out var result) && Enum.IsDefined(result)
            ? result
            : throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
                "The Process protobuf response contained an unrecognized status.");
}

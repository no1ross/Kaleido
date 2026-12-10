using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using Kaleido.Observability;
using Kaleido.Process.Exceptions;
using Kaleido.Process.Grpc.V1;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Grpc.Server;

internal interface IProcessGrpcIdempotency
{
    Task<ProcessExecuteReplyV1> ExecuteAsync(ProcessExecuteRequestV1 request, ServerCallContext context,
        Func<CancellationToken, Task<ProcessExecuteReplyV1>> execute, CancellationToken cancellationToken);
}

internal sealed partial class ProcessGrpcIdempotency(
    IProcessIdempotencyStore store,
    KaleidoProcessGrpcOptions options,
    KaleidoServiceOptions service,
    IKaleidoCorrelationContextAccessor correlation,
    TimeProvider time,
    ILogger<ProcessGrpcIdempotency> logger) : IProcessGrpcIdempotency
{
    private const string ReplayFormat = "kaleido-process-grpc-proto-v1";
    private const int MaxKeyLength = 200;
    private const int MinAnonymousKeyLength = 16;

    public async Task<ProcessExecuteReplyV1> ExecuteAsync(ProcessExecuteRequestV1 request, ServerCallContext context,
        Func<CancellationToken, Task<ProcessExecuteReplyV1>> execute, CancellationToken cancellationToken)
    {
        if (!request.HasIdempotencyKey)
        {
            return await ExecuteCallAsync(execute, context, cancellationToken);
        }

        var key = request.IdempotencyKey;
        var caller = Identity(correlation.Current);
        if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength || key.Any(char.IsControl)
            || (string.Equals(caller.Kind, "anonymous", StringComparison.Ordinal) && key.Length < MinAnonymousKeyLength))
        {
            return Refuse(context, StatusCode.InvalidArgument, ProcessorErrorCodes.InvalidIdempotencyKey);
        }

        var now = time.GetUtcNow();
        var admission = new IdempotencyRecord
        {
            Key = RecordKey(service.ServiceName, service.ServiceVersion, caller.Kind, caller.Value, key),
            ProcessorName = service.ServiceName,
            ProcessorVersion = service.ServiceVersion,
            AdmissionId = Guid.NewGuid(),
            RequestHash = Convert.ToHexString(SHA256.HashData(request.ToByteArray())).ToLowerInvariant(),
            State = IdempotencyState.InProgress,
            LeaseUntilUtc = now + options.IdempotencyLease,
            ExpiresUtc = now + options.IdempotencyUnknownOutcomeRetention,
        };
        var existing = await store.AdmitAsync(admission, cancellationToken);
        if (existing is not null)
        {
            return Replay(existing, admission.RequestHash, context);
        }

        try
        {
            var reply = await ExecuteCallAsync(execute, context, cancellationToken);
            await CompleteAsync(context.Status.StatusCode == StatusCode.OK
                ? admission with
                {
                    State = IdempotencyState.Completed,
                    Replay = new IdempotencyReplay(ReplayFormat, reply.ToByteArray()),
                    ExpiresUtc = time.GetUtcNow() + options.IdempotencyRetention,
                }
                : admission with
                {
                    State = IdempotencyState.OutcomeUnknown,
                    ExpiresUtc = time.GetUtcNow() + options.IdempotencyUnknownOutcomeRetention,
                });
            return reply;
        }
        catch
        {
            await CompleteAsync(admission with
            {
                State = IdempotencyState.OutcomeUnknown,
                ExpiresUtc = time.GetUtcNow() + options.IdempotencyUnknownOutcomeRetention,
            });
            throw;
        }
    }

    private static async Task<ProcessExecuteReplyV1> ExecuteCallAsync(
        Func<CancellationToken, Task<ProcessExecuteReplyV1>> execute, ServerCallContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await execute(cancellationToken);
        }
        catch (KaleidoValidationException failure)
        {
            return Refuse(context, StatusCode.InvalidArgument, failure.Code);
        }
        catch (ProcessConcurrencyException failure)
        {
            return Refuse(context, StatusCode.Aborted, failure.Code);
        }
    }

    private ProcessExecuteReplyV1 Replay(IdempotencyRecord existing, string hash, ServerCallContext context)
    {
        if (!string.Equals(existing.RequestHash, hash, StringComparison.Ordinal))
        {
            return Refuse(context, StatusCode.FailedPrecondition, ProcessorErrorCodes.IdempotencyKeyReused);
        }

        if (existing.State == IdempotencyState.InProgress && existing.LeaseUntilUtc > time.GetUtcNow())
        {
            context.ResponseTrailers.Add("retry-after", "2");
            return Refuse(context, StatusCode.Aborted, ProcessorErrorCodes.IdempotencyInProgress);
        }

        if (existing is not { State: IdempotencyState.Completed, Replay: { Format: ReplayFormat } replay })
        {
            return Refuse(context, StatusCode.Aborted, ProcessorErrorCodes.IdempotencyOutcomeUnknown);
        }

        ProcessExecuteReplyV1? reply;
        try
        {
            reply = ProcessExecuteReplyV1.Parser.ParseFrom(replay.Payload);
        }
        catch (InvalidProtocolBufferException)
        {
            reply = null;
        }

        if (reply?.Result is not null)
        {
            reply.Replayed = true;
            return reply;
        }

        return Refuse(context, StatusCode.Aborted, ProcessorErrorCodes.IdempotencyOutcomeUnknown);
    }

    private async Task CompleteAsync(IdempotencyRecord final)
    {
        try
        {
            if (!await store.CompleteAsync(final, CancellationToken.None))
            {
                LogNotAccepted(logger, final.Key);
            }
        }
        catch (Exception failure)
        {
            LogFinalizationFailed(logger, failure, final.Key);
        }
    }

    private static ProcessExecuteReplyV1 Refuse(ServerCallContext context, StatusCode status, string code)
    {
        context.Status = new Status(status, "The Process gRPC request could not be completed.");
        context.ResponseTrailers.Add("kaleido-error-code", code);
        return new ProcessExecuteReplyV1();
    }

    private static (string Kind, string Value) Identity(KaleidoCorrelationContext caller) =>
        caller.CallerId is { } id ? ("id", id) : caller.CallerName is { } name ? ("name", name) : ("anonymous", string.Empty);

    internal static string RecordKey(string service, string? version, string kind, string identity, string key)
    {
        var framed = string.Concat(Frame(service), Frame(version ?? string.Empty), Frame(kind), Frame(identity), Frame(key));
        return "v2:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(framed))).ToLowerInvariant();
    }

    private static string Frame(string part) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{part.Length}:{part}");

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Process gRPC idempotency admission could not be finalized for record {RecordKey}.")]
    private static partial void LogNotAccepted(ILogger logger, string recordKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "A Process gRPC idempotency outcome could not be stored for record {RecordKey}.")]
    private static partial void LogFinalizationFailed(ILogger logger, Exception failure, string recordKey);
}

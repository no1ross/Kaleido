using System.Security.Cryptography;
using Google.Protobuf;
using Grpc.Core;
using Kaleido.Exceptions;
using Kaleido.Observability;
using Kaleido.Process.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq.Protected;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcIdempotencyTests : SutFixture
{
    private readonly Mock<IProcessIdempotencyStore> store = new();
    private readonly Mock<IKaleidoCorrelationContextAccessor> correlation = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));

    private ProcessGrpcIdempotency CreateSut() => new(store.Object, new KaleidoProcessGrpcOptions(),
        new KaleidoServiceOptions { ServiceName = "clinic", ServiceVersion = "1" }, correlation.Object, time,
        Mock.Of<ILogger<ProcessGrpcIdempotency>>());

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("short")]
    [InlineData("valid-key-with-\n-control")]
    public async Task ExecuteAsync_RejectsUnsafeAnonymousKeysBeforeAdmission(string key)
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { RequestId = "request" });
        var call = CreateCall();

        var reply = await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = key }, call.Object,
            _ => throw new InvalidOperationException("An unsafe key must not execute."), TestContext.Current.CancellationToken);

        Assert.Null(reply.Result);
        Assert.Equal(StatusCode.InvalidArgument, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.InvalidIdempotencyKey);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_RejectsOversizedKeysBeforeAdmission()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        var call = CreateCall();

        await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = new string('x', 201) }, call.Object,
            _ => throw new InvalidOperationException("An oversized key must not execute."), TestContext.Current.CancellationToken);

        Assert.Equal(StatusCode.InvalidArgument, call.Object.Status.StatusCode);
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_UsesNamedCallerIdentityWhenNoCallerIdWasAvailable()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerName = "alice" });
        IdempotencyRecord? admitted = null;
        store.Setup(x => x.AdmitAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .Callback<IdempotencyRecord, CancellationToken>((record, _) => admitted = record).ReturnsAsync((IdempotencyRecord?)null);
        store.Setup(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None)).ReturnsAsync(true);
        var call = CreateCall();

        await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = "named-key" }, call.Object,
            _ => Task.FromResult(new ProcessExecuteReplyV1()), TestContext.Current.CancellationToken);

        Assert.Equal(ProcessGrpcIdempotency.RecordKey("clinic", "1", "name", "alice", "named-key"), admitted?.Key);
        Assert.NotEqual(ProcessGrpcIdempotency.RecordKey("clinic", "1", "id", "alice", "named-key"), admitted?.Key);
    }

    [Fact]
    public void RecordKey_TreatsAbsentVersionAsEmptyWithoutConflatingDifferentParts()
    {
        Assert.Equal(ProcessGrpcIdempotency.RecordKey("clinic", "", "id", "alice", "key"),
            ProcessGrpcIdempotency.RecordKey("clinic", null, "id", "alice", "key"));
        Assert.NotEqual(ProcessGrpcIdempotency.RecordKey("clinic", null, "id", "alice", "key"),
            ProcessGrpcIdempotency.RecordKey("clinic", null, "id", "alic", "ekey"));
    }

    [Fact]
    public async Task ExecuteAsync_ReplaysCompletedProtobufInsteadOfRunningTheStepTwice()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        IdempotencyRecord? saved = null;
        store.Setup(x => x.AdmitAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => saved);
        store.Setup(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None))
            .Callback<IdempotencyRecord, CancellationToken>((result, _) => saved = result).ReturnsAsync(true);
        var request = new ProcessExecuteRequestV1 { IdempotencyKey = "one-logical-call" };
        var sut = CreateSut();
        var call = Mock.Of<ServerCallContext>();
        var executions = 0;
        Task<ProcessExecuteReplyV1> Run(CancellationToken token)
        {
            executions++;
            return Task.FromResult(new ProcessExecuteReplyV1
            {
                Result = new ProcessResultV1 { ProcessId = Guid.Empty.ToString("D"), State = "Complete" },
            });
        }

        var first = await sut.ExecuteAsync(request, call, Run, TestContext.Current.CancellationToken);
        var replayed = await sut.ExecuteAsync(request, call, Run, TestContext.Current.CancellationToken);

        Assert.False(first.Replayed);
        Assert.True(replayed.Replayed);
        Assert.Equal(1, executions);
        Assert.Equal("kaleido-process-grpc-proto-v1", saved?.Replay?.Format);
    }

    [Theory]
    [InlineData(false, StatusCode.InvalidArgument, ProcessorErrorCodes.InvalidRequest)]
    [InlineData(true, StatusCode.Aborted, ProcessorErrorCodes.ProcessConflict)]
    public async Task ExecuteAsync_MapsExpectedStepFailuresAndStoresAnUnknownOutcome(
        bool concurrency, StatusCode expectedStatus, string expectedCode)
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        IdempotencyRecord? completed = null;
        store.Setup(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None))
            .Callback<IdempotencyRecord, CancellationToken>((record, _) => completed = record).ReturnsAsync(true);
        var call = CreateCall();
        var failure = concurrency ? (Exception)new ProcessConcurrencyException(Guid.NewGuid())
            : new KaleidoValidationException(ProcessorErrorCodes.InvalidRequest, "Invalid step input.");

        var reply = await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = "failed-step" },
            call.Object, _ => Task.FromException<ProcessExecuteReplyV1>(failure), TestContext.Current.CancellationToken);

        Assert.Null(reply.Result);
        Assert.Equal(expectedStatus, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code" && trailer.Value == expectedCode);
        Assert.Equal(IdempotencyState.OutcomeUnknown, completed?.State);
        Assert.Null(completed?.Replay);
    }

    [Fact]
    public async Task ExecuteAsync_PreservesUnexpectedStepFailureAndFinalizesUnknownOutcome()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        IdempotencyRecord? completed = null;
        store.Setup(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None))
            .Callback<IdempotencyRecord, CancellationToken>((record, _) => completed = record).ReturnsAsync(true);
        var failure = new InvalidOperationException("The step failed after admission.");

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateSut().ExecuteAsync(
            new ProcessExecuteRequestV1 { IdempotencyKey = "failed-step" }, Mock.Of<ServerCallContext>(),
            _ => Task.FromException<ProcessExecuteReplyV1>(failure), TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(IdempotencyState.OutcomeUnknown, completed?.State);
        store.Verify(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_CanceledStepFinalizesUnknownOutcomeWithoutSwallowingCancellation()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        IdempotencyRecord? completed = null;
        store.Setup(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None))
            .Callback<IdempotencyRecord, CancellationToken>((record, _) => completed = record).ReturnsAsync(true);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().ExecuteAsync(
            new ProcessExecuteRequestV1 { IdempotencyKey = "canceled-step" }, CreateCall().Object,
            _ => Task.FromCanceled<ProcessExecuteReplyV1>(cancellation.Token), cancellation.Token));

        Assert.Equal(IdempotencyState.OutcomeUnknown, completed?.State);
        store.Verify(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_RefusesCorruptCompletedReplayWithoutExecuting(bool malformedProtobuf)
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        var request = new ProcessExecuteRequestV1 { IdempotencyKey = "completed-step" };
        store.Setup(x => x.AdmitAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotencyRecord admission, CancellationToken _) => admission with
            {
                State = IdempotencyState.Completed,
                Replay = new IdempotencyReplay("kaleido-process-grpc-proto-v1",
                    malformedProtobuf ? [0xff] : new ProcessExecuteReplyV1().ToByteArray()),
            });
        var call = CreateCall();

        var reply = await CreateSut().ExecuteAsync(request, call.Object,
            _ => throw new InvalidOperationException("Completed calls must not execute again."), TestContext.Current.CancellationToken);

        Assert.Null(reply.Result);
        Assert.Equal(StatusCode.Aborted, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.IdempotencyOutcomeUnknown);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsAnActiveLeaseWithRetryAdvice()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        store.Setup(x => x.AdmitAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotencyRecord admission, CancellationToken _) => admission with
            {
                LeaseUntilUtc = time.GetUtcNow().AddTicks(1),
            });
        var call = CreateCall();

        var reply = await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = "ongoing-step" },
            call.Object, _ => throw new InvalidOperationException("An active lease must not execute."),
            TestContext.Current.CancellationToken);

        Assert.Null(reply.Result);
        Assert.Equal(StatusCode.Aborted, call.Object.Status.StatusCode);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "retry-after" && trailer.Value == "2");
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.IdempotencyInProgress);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ExecuteAsync_DoesNotRecommendRetryOnceAnUnfinishedLeaseHasExpired(int elapsedTicks)
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        store.Setup(x => x.AdmitAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotencyRecord admission, CancellationToken _) =>
            {
                time.Advance(new KaleidoProcessGrpcOptions().IdempotencyLease + TimeSpan.FromTicks(elapsedTicks));
                return admission;
            });
        var call = CreateCall();

        var reply = await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = "unfinished-step" },
            call.Object, _ => throw new InvalidOperationException("An unknown outcome must not run again."),
            TestContext.Current.CancellationToken);

        Assert.Null(reply.Result);
        Assert.DoesNotContain(call.Object.ResponseTrailers, trailer => trailer.Key == "retry-after");
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.IdempotencyOutcomeUnknown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ReturnsSuccessfulReplyEvenWhenStoreRefusesOrThrowsDuringFinalization(bool throws)
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        var completion = store.Setup(x => x.CompleteAsync(It.IsAny<IdempotencyRecord>(), CancellationToken.None));
        if (throws)
        {
            completion.ThrowsAsync(new InvalidOperationException("Store unavailable."));
        }
        else
        {
            completion.ReturnsAsync(false);
        }

        var reply = await CreateSut().ExecuteAsync(new ProcessExecuteRequestV1 { IdempotencyKey = "successful-step" },
            Mock.Of<ServerCallContext>(), _ => Task.FromResult(new ProcessExecuteReplyV1
            {
                Result = new ProcessResultV1 { ProcessId = Guid.NewGuid().ToString("D") },
            }), TestContext.Current.CancellationToken);

        Assert.NotNull(reply.Result);
        store.Verify(x => x.CompleteAsync(It.Is<IdempotencyRecord>(record => record.State == IdempotencyState.Completed),
            CancellationToken.None), Times.Once);
    }

    private static Mock<ServerCallContext> CreateCall()
    {
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);
        var status = Status.DefaultSuccess;
        call.Protected().SetupGet<Status>("StatusCore").Returns(() => status);
        call.Protected().SetupSet<Status>("StatusCore", ItExpr.IsAny<Status>())
            .Callback(value => status = value);
        return call;
    }

    [Fact]
    public async Task ExecuteAsync_NeverInterpretsAnHttpReplayAsAProtobufAnswer()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { CallerId = "alice" });
        var request = new ProcessExecuteRequestV1 { IdempotencyKey = "one-logical-call" };
        store.Setup(x => x.AdmitAsync(It.IsAny<IdempotencyRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdempotencyRecord
            {
                Key = ProcessGrpcIdempotency.RecordKey("clinic", "1", "id", "alice", request.IdempotencyKey),
                ProcessorName = "clinic",
                ProcessorVersion = "1",
                AdmissionId = Guid.NewGuid(),
                RequestHash = Convert.ToHexString(SHA256.HashData(request.ToByteArray())).ToLowerInvariant(),
                State = IdempotencyState.Completed,
                Replay = new IdempotencyReplay("kaleido-process-http-json-v1", []),
                ExpiresUtc = time.GetUtcNow().AddDays(1),
            });
        var call = new Mock<ServerCallContext>();
        call.Protected().SetupGet<global::Grpc.Core.Metadata>("ResponseTrailersCore").Returns([]);

        var answer = await CreateSut().ExecuteAsync(request, call.Object,
            _ => throw new InvalidOperationException("The Process step must never execute."), TestContext.Current.CancellationToken);

        Assert.Null(answer.Result);
        Assert.Contains(call.Object.ResponseTrailers, trailer => trailer.Key == "kaleido-error-code"
            && trailer.Value == ProcessorErrorCodes.IdempotencyOutcomeUnknown);
    }
}

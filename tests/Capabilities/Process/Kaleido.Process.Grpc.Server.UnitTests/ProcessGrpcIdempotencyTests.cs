using System.Security.Cryptography;
using Google.Protobuf;
using Grpc.Core;
using Kaleido.Observability;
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

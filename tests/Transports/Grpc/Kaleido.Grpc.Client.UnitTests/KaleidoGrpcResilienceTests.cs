using Grpc.Core;
using Microsoft.Extensions.Time.Testing;
using Polly.CircuitBreaker;

namespace Kaleido.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcResilienceTests : SutFixture
{
    private static KaleidoGrpcResilience CreateSut(FakeTimeProvider time, KaleidoGrpcResilienceOptions? options = null) =>
        new(options ?? new KaleidoGrpcResilienceOptions(), time);

    [Theory]
    [InlineData(StatusCode.Unavailable, false, null, null, 2)]
    [InlineData(StatusCode.DeadlineExceeded, true, null, null, 2)]
    [InlineData(StatusCode.ResourceExhausted, false, null, null, 2)]
    [InlineData(StatusCode.Aborted, true, "running", "running", 2)]
    [InlineData(StatusCode.Aborted, false, "running", "running", 1)]
    [InlineData(StatusCode.Aborted, true, "running", "unknown-outcome", 1)]
    [InlineData(StatusCode.Aborted, true, "running", "denied", 1)]
    [InlineData(StatusCode.InvalidArgument, true, null, null, 1)]
    [InlineData(StatusCode.Internal, true, null, null, 1)]
    public async Task ExecuteAsync_RetriesOnlyApprovedOutcomes(StatusCode status, bool write, string? code, string? trailer, int expected)
    {
        var time = new FakeTimeProvider();
        var sut = CreateSut(time, new() { MaxRetryAttempts = 1, RetryDelay = TimeSpan.FromSeconds(1) });
        var calls = 0;
        var pending = sut.ExecuteAsync<int>(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                var trailers = new Metadata();
                if (trailer is not null)
                {
                    trailers.Add("kaleido-error-code", trailer);
                }
                throw new RpcException(new Status(status, "failure"), trailers);
            }

            return Task.FromResult(42);
        }, "process", "1", new Uri("https://gateway.example"), write, code, TestContext.Current.CancellationToken);

        for (var tick = 0; tick < 10 && !pending.IsCompleted; tick++)
        {
            await Task.Yield();
            time.Advance(TimeSpan.FromSeconds(2));
        }

        if (expected == 1)
        {
            await Assert.ThrowsAsync<RpcException>(() => pending);
        }
        else
        {
            Assert.Equal(42, await pending);
        }
        Assert.Equal(expected, calls);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesTransportIoCodedInternalWithoutRetryingOrdinaryInternalErrors()
    {
        var time = new FakeTimeProvider();
        var sut = CreateSut(time, new() { MaxRetryAttempts = 1, RetryDelay = TimeSpan.FromSeconds(1) });
        var calls = 0;
        var pending = sut.ExecuteAsync<int>(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new RpcException(new Status(StatusCode.Internal, "connection failed", new HttpRequestException()));
            }

            return Task.FromResult(42);
        }, "process", "1", new Uri("https://gateway.example"), true, "running", TestContext.Current.CancellationToken);

        for (var tick = 0; tick < 10 && !pending.IsCompleted; tick++)
        {
            await Task.Yield();
            time.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.Equal(42, await pending);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ExecuteAsync_DisabledPassesThroughWithoutRetry()
    {
        var sut = CreateSut(new FakeTimeProvider(), new() { Enabled = false });
        var calls = 0;
        await Assert.ThrowsAsync<RpcException>(() => sut.ExecuteAsync<int>(_ =>
        {
            calls++;
            throw new RpcException(new Status(StatusCode.Unavailable, "unavailable"));
        }, "process", "1", new Uri("https://gateway.example"), false, null, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_CapsServerRetryAfterAndKeepsTheSameDelegate()
    {
        var time = new FakeTimeProvider();
        var sut = CreateSut(time, new() { MaxRetryAttempts = 1, MaxRetryDelay = TimeSpan.FromSeconds(2) });
        var calls = 0;
        var trailers = new Metadata { { "retry-after", "100" } };
        var pending = sut.ExecuteAsync<int>(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new RpcException(new Status(StatusCode.Unavailable, "unavailable"), trailers);
            }

            return Task.FromResult(42);
        }, "registry", "1", new Uri("https://gateway.example"), false, null, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.Equal(1, calls);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(42, await pending);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ExecuteAsync_PropagatesCallerCancellationWithoutRetry()
    {
        var time = new FakeTimeProvider();
        var sut = CreateSut(time);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var pending = sut.ExecuteAsync<int>(async token =>
        {
            calls++;
            await Task.Delay(Timeout.InfiniteTimeSpan, time, token);
            return 1;
        }, "process", "1", new Uri("https://gateway.example"), false, null, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_InProgressReplayDoesNotOpenTheTransportCircuit()
    {
        var sut = CreateSut(new FakeTimeProvider(), new()
        {
            MaxRetryAttempts = 0,
            CircuitBreakerMinimumThroughput = 2,
        });
        var calls = 0;
        Task<int> InProgress(CancellationToken _)
        {
            calls++;
            throw new RpcException(new Status(StatusCode.Aborted, "in progress"),
                new Metadata { { "kaleido-error-code", "running" } });
        }

        for (var index = 0; index < 3; index++)
        {
            await Assert.ThrowsAsync<RpcException>(() => sut.ExecuteAsync<int>(InProgress,
                "process", "1", new Uri("https://gateway.example"), true, "running", TestContext.Current.CancellationToken));
        }

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task ExecuteAsync_IsolatesBreakersByServiceAndReclosesAfterBreak()
    {
        var time = new FakeTimeProvider();
        var sut = CreateSut(time, new()
        {
            MaxRetryAttempts = 0,
            CircuitBreakerMinimumThroughput = 2,
            CircuitBreakerBreakDuration = TimeSpan.FromSeconds(5),
        });
        var origin = new Uri("https://gateway.example");
        var calls = 0;
        Task<int> Failing(CancellationToken _)
        {
            calls++;
            throw new RpcException(new Status(StatusCode.Unavailable, "unavailable"));
        }

        for (var index = 0; index < 2; index++)
        {
            await Assert.ThrowsAsync<RpcException>(() => sut.ExecuteAsync<int>(Failing, "process", "1", origin, false, null, TestContext.Current.CancellationToken));
        }
        await Assert.ThrowsAsync<BrokenCircuitException>(() => sut.ExecuteAsync<int>(Failing, "process", "1", origin, false, null, TestContext.Current.CancellationToken));
        Assert.Equal(2, calls);
        Assert.Equal(42, await sut.ExecuteAsync(_ => Task.FromResult(42), "queryable", "1", origin, false, null, TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(42, await sut.ExecuteAsync(_ => Task.FromResult(42), "process", "1", origin, false, null, TestContext.Current.CancellationToken));
    }
}

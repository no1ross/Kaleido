using System.Collections.Concurrent;
using System.Globalization;
using Grpc.Core;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace Kaleido.Grpc.Client;

internal interface IKaleidoGrpcResilience
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> call, string serviceName,
        string serviceVersion, Uri approvedOrigin, bool keyedWrite, string? inProgressCode,
        CancellationToken cancellationToken);
}

internal sealed class KaleidoGrpcResilience(KaleidoGrpcResilienceOptions options, TimeProvider timeProvider) : IKaleidoGrpcResilience
{
    private static readonly ResiliencePropertyKey<string?> InProgressCode = new("kaleido-in-progress-code");
    private static readonly ResiliencePropertyKey<bool> KeyedWrite = new("kaleido-keyed-write");
    private readonly ConcurrentDictionary<(string Service, string Version, Uri Origin, bool Write), ResiliencePipeline> _pipelines = new();

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> call, string serviceName,
        string serviceVersion, Uri approvedOrigin, bool keyedWrite, string? inProgressCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceVersion);
        ArgumentNullException.ThrowIfNull(approvedOrigin);
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Enabled)
        {
            return await call(cancellationToken).ConfigureAwait(false);
        }

        var pipeline = _pipelines.GetOrAdd((serviceName, serviceVersion, approvedOrigin, keyedWrite), static (_, owner) => owner.BuildPipeline(), this);
        var context = ResilienceContextPool.Shared.Get(cancellationToken);
        context.Properties.Set(InProgressCode, inProgressCode);
        context.Properties.Set(KeyedWrite, keyedWrite);
        try
        {
            return await pipeline.ExecuteAsync(async (ctx, state) =>
                await state(ctx.CancellationToken).ConfigureAwait(false), context, call).ConfigureAwait(false);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    private ResiliencePipeline BuildPipeline()
    {
        var builder = new ResiliencePipelineBuilder { TimeProvider = timeProvider };
        builder.AddTimeout(options.TotalTimeout);
        if (options.MaxRetryAttempts > 0)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = options.MaxRetryAttempts,
                Delay = options.RetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = args => ValueTask.FromResult(IsTransient(args.Outcome.Exception, args.Context)),
                DelayGenerator = args => ValueTask.FromResult(RetryAfter(args.Outcome.Exception)),
            });
        }
        builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions
        {
            FailureRatio = options.CircuitBreakerFailureRatio,
            MinimumThroughput = options.CircuitBreakerMinimumThroughput,
            SamplingDuration = options.CircuitBreakerSamplingDuration,
            BreakDuration = options.CircuitBreakerBreakDuration,
            ShouldHandle = args => ValueTask.FromResult(IsTransportTransient(args.Outcome.Exception)),
        });
        builder.AddTimeout(options.AttemptTimeout);
        return builder.Build();
    }

    private static bool IsTransient(Exception? exception, ResilienceContext context) =>
        IsTransportTransient(exception)
        || (exception is RpcException { StatusCode: StatusCode.Aborted } rpc
            && context.Properties.GetValue(KeyedWrite, defaultValue: false)
            && context.Properties.GetValue(InProgressCode, defaultValue: null) is { Length: > 0 } expected
            && string.Equals(rpc.Trailers.GetValue("kaleido-error-code"), expected, StringComparison.Ordinal));

    private static bool IsTransportTransient(Exception? exception) =>
        exception is RpcException rpc
        && (rpc.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.ResourceExhausted
            || (rpc.StatusCode == StatusCode.Internal && rpc.Status.DebugException is HttpRequestException or IOException));

    private TimeSpan? RetryAfter(Exception? exception)
    {
        if (exception is not RpcException rpc ||
            !double.TryParse(rpc.Trailers.GetValue("retry-after"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds <= 0)
        {
            return null;
        }

        return TimeSpan.FromSeconds(Math.Min(seconds, options.MaxRetryDelay.TotalSeconds));
    }
}

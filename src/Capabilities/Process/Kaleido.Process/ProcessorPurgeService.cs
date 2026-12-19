using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process;

internal sealed partial class ProcessorPurgeService(
    IServiceScopeFactory scopeFactory,
    KaleidoServiceOptions serviceOptions,
    KaleidoProcessPurgeOptions options,
    TimeProvider time,
    ILogger<ProcessorPurgeService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var count = await PurgeDueAsync(stoppingToken);
                    if (count > 0)
                    {
                        LogPurged(logger, count);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogPurgeFailed(logger, exception.GetType().Name);
                }

                await Task.Delay(options.Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
    }

    internal async Task<int> PurgeDueAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow() - options.Retention;
        var active = new List<ProcessStoreScope>(options.RetiredVersions.Count + 1)
        {
            new(serviceOptions.ServiceName, serviceOptions.ServiceVersion),
        };
        active.AddRange(options.RetiredVersions.Select(version => new ProcessStoreScope(serviceOptions.ServiceName, version)));
        var remaining = options.MaxBatchesPerRun;
        var purged = 0;
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IProcessContextStore>();

        while (remaining > 0 && active.Count > 0)
        {
            for (var index = 0; index < active.Count && remaining > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = await store.PurgeEndedAsync(active[index], cutoff, options.BatchSize, cancellationToken);
                if (count is < 0 || count > options.BatchSize)
                {
                    throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
                        "The context store returned an invalid Process purge count.");
                }

                purged += count;
                remaining--;
                if (count < options.BatchSize)
                {
                    active.RemoveAt(index);
                }
                else
                {
                    index++;
                }
            }
        }

        return purged;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} ended Process contexts.")]
    private static partial void LogPurged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ended Process cleanup failed ({ExceptionType}); it will retry at the next interval.")]
    private static partial void LogPurgeFailed(ILogger logger, string exceptionType);
}

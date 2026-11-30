using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.Http.Client;

internal sealed partial class KaleidoLocalRegistryWarmup(
    IServiceScopeFactory scopes,
    KaleidoClientOptions options,
    TimeProvider time,
    ILogger<KaleidoLocalRegistryWarmup> logger) : BackgroundService
{
    private const int MaxConcurrentReads = 8;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var gate = new SemaphoreSlim(MaxConcurrentReads);
        try
        {
            await Task.WhenAll(options.Targets.Select(target => WarmAsync(target, gate, stoppingToken)));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task WarmAsync(KaleidoDirectTargetOptions target, SemaphoreSlim gate, CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            await gate.WaitAsync(stoppingToken);
            try
            {
                using var scope = scopes.CreateScope();
                var resolver = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryTargetResolver>();
                await resolver.ResolveAsync(target.ServiceName, target.ServiceVersion, ["http"], stoppingToken);
                if (failures > 0)
                {
                    LogRecovered(logger, target.ServiceName, target.ServiceVersion);
                }

                return;
            }
            catch (KaleidoRegistryClientException error) when (!stoppingToken.IsCancellationRequested)
            {
                if (failures == 0)
                {
                    LogUnavailable(logger, target.ServiceName, target.ServiceVersion, error.Code);
                }
            }
            finally
            {
                gate.Release();
            }

            await Task.Delay(RegistryRetry.After(failures++), time, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Direct Registry target '{ServiceName}' version '{ServiceVersion}' could not be read ({Code}); retrying in the background.")]
    private static partial void LogUnavailable(ILogger logger, string serviceName, string serviceVersion, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Direct Registry target '{ServiceName}' version '{ServiceVersion}' is available after retry.")]
    private static partial void LogRecovered(ILogger logger, string serviceName, string serviceVersion);
}

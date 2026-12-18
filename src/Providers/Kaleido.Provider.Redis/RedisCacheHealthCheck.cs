using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.Redis;

internal sealed class RedisCacheHealthCheck(IDistributedCache cache) : IHealthCheck
{
    internal const string Name = "kaleido-redis-cache";
    private const string ProbeKey = "kaleido:health:derived-cache-probe";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            await cache.GetAsync(ProbeKey, timeout.Token).WaitAsync(timeout.Token);
            return HealthCheckResult.Healthy("The optional derived cache answers read requests.");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Degraded("The optional derived cache did not answer the read probe.");
        }
    }
}

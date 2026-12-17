using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Provider.InMemory;

internal sealed class InMemoryStoreHealthCheckOfT<TStore>(TStore store) : IHealthCheck where TStore : class
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = store;
        return Task.FromResult(HealthCheckResult.Healthy("The selected in-memory store is available in this process; no durability is implied."));
    }
}

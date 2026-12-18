using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido.Registry.Server;

// The in-process store has no external dependency to probe. Durable providers register their own
// cheap connectivity checks under the same health-check name when they are explicitly selected.
internal sealed class RegistryStoreHealthCheck : IHealthCheck
{
    internal const string Name = "kaleido-registry-store";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Healthy("The in-memory registry store is available."));
}

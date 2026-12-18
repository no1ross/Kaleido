using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kaleido;

internal sealed class KaleidoHealthCheckDecorator(
    IHealthCheck inner,
    string name,
    HealthStatus failureStatus,
    IKaleidoHealthTransitionRecorder recorder) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await inner.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false);
            recorder.Record(name, result.Status);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            recorder.Record(name, failureStatus);
            throw;
        }
    }
}

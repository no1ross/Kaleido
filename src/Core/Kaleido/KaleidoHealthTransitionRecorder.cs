using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace Kaleido;

internal interface IKaleidoHealthTransitionRecorder
{
    void Record(string name, HealthStatus status);
}

internal sealed partial class KaleidoHealthTransitionRecorder(ILogger<KaleidoHealthTransitionRecorder> logger)
    : IKaleidoHealthTransitionRecorder
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HealthStatus> _statuses = new(StringComparer.Ordinal);

    public void Record(string name, HealthStatus status)
    {
        lock (_gate)
        {
            var previous = _statuses.GetValueOrDefault(name, HealthStatus.Healthy);
            if (_statuses.TryGetValue(name, out var recorded) && recorded == status)
            {
                return;
            }

            _statuses[name] = status;
            if (previous == status)
            {
                return;
            }

            if (status == HealthStatus.Healthy)
            {
                Recovered(logger, name, previous, status);
            }
            else
            {
                Failed(logger, name, previous, status);
            }
        }
    }

    [LoggerMessage(EventId = 5710, Level = LogLevel.Warning,
        Message = "Kaleido health check {CheckName} transitioned from {PreviousStatus} to {NewStatus}")]
    private static partial void Failed(ILogger logger, string checkName, HealthStatus previousStatus, HealthStatus newStatus);

    [LoggerMessage(EventId = 5711, Level = LogLevel.Information,
        Message = "Kaleido health check {CheckName} transitioned from {PreviousStatus} to {NewStatus}")]
    private static partial void Recovered(ILogger logger, string checkName, HealthStatus previousStatus, HealthStatus newStatus);
}

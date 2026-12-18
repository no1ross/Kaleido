using System.Collections.Immutable;
using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Server;

internal interface IRegistryHealthExpectations
{
    IReadOnlyCollection<(string ServiceName, string ServiceVersion)> ApprovedServices { get; }

    bool IsValid { get; }
}

// A background reader publishes only logical service/version states. The probe never reads the store,
// cache, or an instance and never exposes a physical address or a store exception.
internal sealed class RegistryCompletenessHealthCheck(IRegistryHealthView source, KaleidoRegistryOptions options, TimeProvider time,
    IEnumerable<IRegistryHealthExpectations> expectations, IKaleidoHealthTransitionRecorder transitions)
    : BackgroundService, IHealthCheck, IAsyncDisposable
{
    internal const string Name = "kaleido-registry-completeness";
    private static readonly HealthCheckResult NotReady = HealthCheckResult.Degraded("The registry health view is not available.");
    private readonly Lock _gate = new();
    private HealthCheckResult _snapshot = NotReady;
    private long _generation;
    private Task<RegistryView>? _inFlight;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_snapshot);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RefreshAsync(stoppingToken);
            using var timer = new PeriodicTimer(options.HeartbeatInterval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RefreshAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            Task<RegistryView>? pending;
            lock (_gate)
            {
                pending = _inFlight;
            }

            if (pending is not null)
            {
                try
                {
                    await pending;
                }
                catch (Exception)
                {
                    lock (_gate)
                    {
                        _snapshot = NotReady;
                    }
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        if (ExecuteTask is { } execution)
        {
            try
            {
                await execution.WaitAsync(TimeSpan.FromSeconds(2), time);
            }
            catch (Exception)
            {
                lock (_gate)
                {
                    _snapshot = NotReady;
                }
            }
        }
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        long generation = 0;
        try
        {
            Task<RegistryView> read;
            lock (_gate)
            {
                if (_inFlight is { IsCompleted: false })
                {
                    return;
                }

                generation = ++_generation;
                read = source.GetHealthViewAsync(CancellationToken.None);
                _inFlight = read;
            }

            var view = await read.WaitAsync(timeout.Token);
            Publish(generation, Classify(view));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Publish(generation, NotReady);
        }
    }

    private void Publish(long generation, HealthCheckResult result)
    {
        bool changed;
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            changed = _snapshot.Status != result.Status;
            _snapshot = result;
        }

        if (changed)
        {
            transitions.Record(Name, result.Status);
        }
    }

    private HealthCheckResult Classify(RegistryView view)
    {
        var missing = view.Contents.Diagnostics.MissingServices.Count + MissingApproved(view, expectations);
        var unavailable = Count(view.Status, RegistryAvailabilityNames.Unavailable);
        var unknown = Count(view.Status, RegistryAvailabilityNames.Unknown);
        var partial = Count(view.Status, RegistryAvailabilityNames.Degraded);
        var unconfirmed = view.Status.Services.Sum(x => x.UnknownInstances);
        var data = ImmutableDictionary.Create<string, object>(StringComparer.Ordinal)
            .Add("missing", missing).Add("unavailable", unavailable).Add("unknown", unknown)
            .Add("partial", partial).Add("unconfirmedInstances", unconfirmed);
        return (expectations.Any(x => !x.IsValid), missing > 0 || unavailable > 0, unknown > 0 || partial > 0 || unconfirmed > 0) switch
        {
            (true, _, _) => HealthCheckResult.Unhealthy("Router approval configuration is invalid.", data: data),
            (_, true, _) => HealthCheckResult.Unhealthy("Expected or registered service versions are unavailable.", data: data),
            (_, _, true) => HealthCheckResult.Degraded("Service version availability is partial or unknown.", data: data),
            _ => HealthCheckResult.Healthy("Every registered and expected service version has ready instances.", data),
        };
    }

    private static int MissingApproved(RegistryView view, IEnumerable<IRegistryHealthExpectations> expectations) =>
        expectations.SelectMany(x => x.ApprovedServices)
            .DistinctBy(x => (x.ServiceName.ToUpperInvariant(), x.ServiceVersion))
            .Count(target => !view.Status.Services.Any(service =>
                    string.Equals(service.Service.Name, target.ServiceName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(service.Service.Version, target.ServiceVersion, StringComparison.Ordinal))
                && !view.Contents.Diagnostics.MissingServices.Any(item =>
                    string.Equals(item.Service.Name, target.ServiceName, StringComparison.OrdinalIgnoreCase)
                    && (item.Service.Version is null || string.Equals(item.Service.Version, target.ServiceVersion, StringComparison.Ordinal))));

    private static int Count(RegistryStatusDocument status, string wanted) =>
        status.Services.Count(x => string.Equals(x.Availability.Status, wanted, StringComparison.Ordinal));
}

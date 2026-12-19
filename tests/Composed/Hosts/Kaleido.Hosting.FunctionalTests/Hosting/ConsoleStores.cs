using Kaleido.Process;
using Kaleido.Process.Context;
using Kaleido.Process.Exceptions;
using Kaleido.Process.Storage;
using Kaleido.Storage;

namespace Kaleido.Hosting.FunctionalTests.Hosting;

internal sealed class ConsoleProcessStore : IProcessContextStore
{
    private readonly Dictionary<ProcessKey, ProcessContext> _contexts = [];
    private readonly object _sync = new();

    public Task<ProcessContext?> LoadAsync(ProcessKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            return Task.FromResult(_contexts.GetValueOrDefault(key));
        }
    }

    public Task<ProcessContext> SaveAsync(ProcessContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var current = _contexts.GetValueOrDefault(context.Key);
            if ((current?.Version ?? 0) != context.Version)
            {
                throw new ProcessConcurrencyException(context.ProcessId);
            }

            var saved = context with { Version = context.Version + 1 };
            _contexts[context.Key] = saved;
            return Task.FromResult(saved);
        }
    }

    public Task<int> PurgeEndedAsync(ProcessStoreScope scope, DateTimeOffset olderThanUtc, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.ProcessorName, nameof(scope));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxCount, 1000);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var keys = _contexts.Where(entry => entry.Key.ProcessorName == scope.ProcessorName
                    && entry.Key.ProcessorVersion == scope.ProcessorVersion
                    && (entry.Value.State is ProcessExecutionState.Complete or ProcessExecutionState.BusinessFailure)
                    && entry.Value.UpdatedUtc <= olderThanUtc)
                .Take(maxCount).Select(entry => entry.Key).ToArray();
            foreach (var key in keys)
            {
                _contexts.Remove(key);
            }

            return Task.FromResult(keys.Length);
        }
    }
}

internal sealed class ConsoleOutboxStore : IKaleidoOutboxStore
{
    public List<KaleidoOutboxEvent> Events { get; } = [];

    public Task AddAsync(IReadOnlyCollection<KaleidoOutboxEvent> events, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Events.AddRange(events);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<KaleidoOutboxEvent>> ClaimEventsAsync(int maxCount, TimeSpan lease, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task CompleteEventAsync(Guid eventId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task FailEventAsync(Guid eventId, DateTimeOffset? retryAtUtc, string errorMessage, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task RecordRelayAsync(KaleidoOutboxRelay relay, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<KaleidoOutboxStatus> GetStatusAsync(DateTimeOffset now, int backlogMaxCount, CancellationToken cancellationToken) =>
        Task.FromResult(new KaleidoOutboxStatus { DueCount = Math.Min((long)Events.Count, (long)backlogMaxCount + 1) });
}

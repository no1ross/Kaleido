using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.Client;

// A participant holds the unfiltered capability and availability documents separately. Only the
// sync calls the client; readers see the last successfully fetched documents composed in memory.
internal interface ICentralRegistrySource : IKaleidoRegistrySource
{
    bool HasRead { get; }

    TimeSpan NextCheck { get; }

    Task SyncAsync(bool force, CancellationToken cancellationToken);
}

internal sealed partial class CentralRegistrySource(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<CentralRegistrySource> logger)
    : ICentralRegistrySource, IDisposable
{
    internal const string ErrorSource = "registry";

    private static readonly RegistryContractDescriptor Contract = new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };
    private static readonly RegistryAvailabilityDocument NoAvailability = new()
    {
        Contract = Contract,
        Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.MinValue },
        AvailabilityIntervalMilliseconds = (long)RegistryRetry.First.TotalMilliseconds,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Fetched<RegistryDocument>? _capabilities;
    private Fetched<RegistryAvailabilityDocument>? _availability;
    private string? _failure;
    private int _failedReads;
    private RegistryDocument _composed = Unread("The control registry has not been read yet.");

    public bool HasRead => _capabilities is not null && _availability is not null;

    public TimeSpan NextCheck
    {
        get
        {
            if (_failure is null && _capabilities is not null && _availability is { } availability && Pace(availability.Value) is { } every)
            {
                var next = availability.CheckedUtc + every - time.GetUtcNow();
                return next > TimeSpan.Zero ? next : TimeSpan.Zero;
            }

            return RegistryRetry.After(_failedReads - 1);
        }
    }

    public Task<RegistryDocument> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_composed);

    public Task<RegistryAvailabilityDocument> GetAvailabilityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_availability?.Value ?? NoAvailability);

    public Task RefreshAsync(CancellationToken cancellationToken) => SyncAsync(force: true, cancellationToken);

    public void Dispose() => _gate.Dispose();

    public async Task SyncAsync(bool force, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = time.GetUtcNow();
            var failure = default(string);

            if (force || _failure is not null || _availability is null || Pace(_availability.Value) is not { } every || now - _availability.CheckedUtc >= every)
            {
                (_availability, failure) = await FetchAsync((client, etag, ct) => client.GetAvailabilityAsync(etag, ct), "availability", _availability, now, cancellationToken);
            }

            if (force || _failure is not null || Stale(_capabilities, _availability?.Value))
            {
                var (capabilities, capabilitiesFailure) = await FetchAsync((client, etag, ct) => client.GetCapabilitiesAsync(etag, ct), "capabilities", _capabilities, now, cancellationToken);
                _capabilities = capabilities;
                failure ??= capabilitiesFailure;
            }

            _failure = failure;
            _failedReads = failure is null ? 0 : _failedReads + 1;
            _composed = Compose();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool Stale(Fetched<RegistryDocument>? capabilities, RegistryAvailabilityDocument? availability) =>
        capabilities is null
        || availability?.CapabilitiesRevision is not { } current
        || !string.Equals(current, capabilities.Value.Snapshot.Revision, StringComparison.Ordinal);

    private static TimeSpan? Pace(RegistryAvailabilityDocument availability) =>
        availability.AvailabilityIntervalMilliseconds > 0
            ? TimeSpan.FromMilliseconds(Math.Min(availability.AvailabilityIntervalMilliseconds, TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond))
            : null;

    private RegistryDocument Compose()
    {
        if (_capabilities is null)
        {
            return Unread(_failure ?? "The control registry has not been read yet.");
        }

        var capabilities = _capabilities.Value;
        var availability = _availability?.Value ?? NoAvailability;
        var states = availability.Services.ToDictionary(
            x => (x.Service.Name.ToUpperInvariant(), x.Service.Version), x => x.Availability);
        var services = availability.Services.Count == 0
            ? capabilities.Services
            : (IReadOnlyList<ServiceDefinition>)[.. capabilities.Services.Select(x => x with
            {
                Availability = states.GetValueOrDefault((x.Id.Name.ToUpperInvariant(), x.Id.Version))
                    ?? new AvailabilityDefinition { Status = RegistryAvailabilityNames.Unavailable },
            })];

        return capabilities with
        {
            Services = services,
            Snapshot = capabilities.Snapshot with
            {
                GeneratedAt = _availability is null ? capabilities.Snapshot.GeneratedAt : availability.Snapshot.GeneratedAt,
                Revision = _failure is null ? availability.Snapshot.Revision : null,
                Partial = capabilities.Snapshot.Partial || availability.Snapshot.Partial || _failure is not null,
            },
            Diagnostics = _failure is null ? capabilities.Diagnostics : capabilities.Diagnostics with
            {
                Errors = [.. capabilities.Diagnostics.Errors, Failure(_failure)],
            },
        };
    }

    private static RegistryDocument Unread(string reason) => new()
    {
        Contract = Contract,
        Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.MinValue, Partial = true },
        Diagnostics = new RegistryDiagnostics { Errors = [Failure(reason)] },
    };

    private static RegistryError Failure(string reason) => new()
    {
        Code = RegistryClientErrorCodes.RequestFailed,
        Source = ErrorSource,
        Message = reason,
    };

    // Reject unsupported contracts even when an adapter returns them: never replace a good copy with
    // an unknown version, and never return a 304 without a previously validated copy.
    private static bool Supported<T>(T value) where T : class
    {
        var contract = value switch
        {
            RegistryDocument document => document.Contract,
            RegistryAvailabilityDocument document => document.Contract,
            _ => null,
        };
        return contract is not null
            && string.Equals(contract.Name, RegistryContractNames.Registry, StringComparison.Ordinal)
            && string.Equals(contract.Version, RegistryContractNames.Version, StringComparison.Ordinal)
            && value is not RegistryAvailabilityDocument { AvailabilityIntervalMilliseconds: <= 0 };
    }

    private async Task<(Fetched<T>? Fetched, string? Failure)> FetchAsync<T>(
        Func<IKaleidoRegistryClient, string?, CancellationToken, Task<KaleidoRegistryDocument<T>>> fetch,
        string document,
        Fetched<T>? held,
        DateTimeOffset now,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var client = scope.ServiceProvider.GetRequiredService<IKaleidoRegistryClient>();
            var result = await fetch(client, held?.ETag, cancellationToken);

            if (result.NotModified)
            {
                return held is not null
                    ? (held with { CheckedUtc = now }, null)
                    : (null, $"The control registry answered {document} unchanged before it was read.");
            }

            if (result.Value is not { } value)
            {
                return (held, $"The control registry answered {document} with no payload.");
            }

            return Supported(value)
                ? (new Fetched<T>(value, result.ETag, now), null)
                : (held, $"The control registry answered {document} with invalid V1 content or an unsupported contract.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (KaleidoRegistryClientException exception)
        {
            if (exception.Status is { } status)
            {
                LogReadFailed(logger, document, status);
                return (held, $"The control registry answered {status} to {document}.");
            }

            LogReadError(logger, document, exception);
            return (held, $"The control registry could not be read ({document}).");
        }
    }

    private sealed record Fetched<T>(T Value, string? ETag, DateTimeOffset CheckedUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The control registry answered {StatusCode} to {Document}; this host keeps its last copy of the registry.")]
    private static partial void LogReadFailed(ILogger logger, string document, string? statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The control registry could not be read ({Document}); this host keeps its last copy of the registry.")]
    private static partial void LogReadError(ILogger logger, string document, Exception exception);
}

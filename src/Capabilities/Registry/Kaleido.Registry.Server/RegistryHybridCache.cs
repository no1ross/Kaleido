using System.Globalization;
using Kaleido.Contracts.Registry.V1;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;

namespace Kaleido.Registry.Server;

internal interface IRegistryCache
{
    Task<RegistryView> GetViewAsync(Func<long, CancellationToken, Task<RegistryView>> build, CancellationToken cancellationToken);

    Task<RegistryDocument> GetCapabilitiesAsync(string buildKey, Func<CancellationToken, Task<RegistryDocument>> load, CancellationToken cancellationToken);

    Task InvalidateViewAsync(CancellationToken cancellationToken);
}

internal sealed partial class RegistryHybridCache(HybridCache cache, KaleidoRegistryCacheOptions options, ILogger<RegistryHybridCache> logger) : IRegistryCache
{
    private readonly string _viewKey = options.KeyPrefix + ":view";
    private long _viewGeneration;
    private readonly string _capabilityKeyPrefix = options.KeyPrefix + ":capabilities:";
    private readonly HybridCacheEntryOptions _viewOptions = new() { Expiration = options.ViewTtl, LocalCacheExpiration = options.ViewLocalTtl ?? options.ViewTtl };
    private readonly HybridCacheEntryOptions _capabilityOptions = new() { Expiration = options.CapabilitiesTtl, LocalCacheExpiration = options.CapabilitiesLocalTtl ?? options.CapabilitiesTtl };

    public async Task<RegistryView> GetViewAsync(Func<long, CancellationToken, Task<RegistryView>> build, CancellationToken cancellationToken)
    {
        var generation = Interlocked.Read(ref _viewGeneration);
        return await cache.GetOrCreateAsync(ViewKey(generation), (build, generation),
            static (state, token) => new ValueTask<RegistryView>(state.build(state.generation, token)),
            _viewOptions, cancellationToken: cancellationToken);
    }

    public async Task<RegistryDocument> GetCapabilitiesAsync(string buildKey, Func<CancellationToken, Task<RegistryDocument>> load, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync(_capabilityKeyPrefix + buildKey, load,
            static (factory, token) => new ValueTask<RegistryDocument>(factory(token)),
            _capabilityOptions, cancellationToken: cancellationToken);

    public async Task InvalidateViewAsync(CancellationToken cancellationToken)
    {
        var previous = Interlocked.Increment(ref _viewGeneration) - 1;
        try
        {
            await cache.RemoveAsync(ViewKey(previous), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogViewInvalidationFailed(logger, exception);
        }
    }

    private string ViewKey(long generation) => generation == 0
        ? _viewKey
        : _viewKey + ":" + generation.ToString(CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The central registry's cached view could not be invalidated; it will expire at its configured lifetime.")]
    private static partial void LogViewInvalidationFailed(ILogger logger, Exception exception);
}

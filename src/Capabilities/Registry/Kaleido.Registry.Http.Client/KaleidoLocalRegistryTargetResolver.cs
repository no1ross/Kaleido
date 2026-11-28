using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kaleido.Registry.Http.Client;

internal sealed class KaleidoLocalRegistryTargetResolver(
    IHttpClientFactory clients,
    IKaleidoTransportSelector selector,
    IKaleidoCorrelationContextAccessor correlation,
    KaleidoServiceOptions ownService,
    TimeProvider time) : IKaleidoRegistryTargetResolver, IDisposable
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(30);
    private const int CacheLimit = 128;
    private readonly ConcurrentDictionary<string, Cached> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion,
        IReadOnlyCollection<string> supportedTransports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(supportedTransports);
        if (serviceVersion is not { } version || !KaleidoServiceOptions.IsValidServiceName(serviceName)
            || !KaleidoServiceOptions.IsValidServiceVersion(version))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                "Local discovery requires a valid target service name and an explicit service version.");
        }

        var route = KaleidoHttpRoutePrefix.Service(serviceName, version);
        var key = $"/{serviceName.ToLowerInvariant()}/{version}";
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _cache.TryGetValue(key, out var cached);
            if (cached is null || time.GetUtcNow() - cached.CheckedAt >= RefreshAfter)
            {
                cached = await FetchAsync(route, serviceName, version, cached, cancellationToken);
                if (_cache.Count >= CacheLimit && !_cache.ContainsKey(key))
                {
                    _cache.TryRemove(_cache.Keys.First(), out _);
                }

                _cache[key] = cached;
            }

            var registry = cached.Registry;
            var published = registry.Routes is { Count: 1 } routes ? routes.First() : null;
            var transport = published?.Transports is { } transports ? selector.Select(transports, supportedTransports) : null;
            if (published is null || !string.Equals(published.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(published.ServiceVersion, version, StringComparison.Ordinal)
                || transport is null || !string.Equals(transport.GatewayRoute, route, StringComparison.Ordinal)
                || registry.Processes.Any(x => !string.Equals(x.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase) || !string.Equals(x.ServiceVersion, version, StringComparison.Ordinal))
                || registry.Queryables.Any(x => !string.Equals(x.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase) || !string.Equals(x.ServiceVersion, version, StringComparison.Ordinal)))
            {
                throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                    $"The local registry for '{serviceName}' version '{version}' did not publish the expected service route.");
            }

            return new KaleidoRegistryTarget(registry, new RegistryServiceAvailability
            {
                ServiceName = serviceName,
                ServiceVersion = version,
                Status = RegistryStatusNames.NotReported,
                Transports = published.Transports,
            }, transport);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<Cached> FetchAsync(string route, string serviceName, string version, Cached? cached, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, (route + "/registry").TrimStart('/'));
        KaleidoCallContext.MarkServiceOwn(request);
        request.Options.Set(KaleidoClientCallLoggingHandler.TargetService, serviceName);
        request.StampKaleidoCorrelation(correlation.Current, localServiceName: ownService.ServiceName);
        if (cached?.ETag is { } etag)
        {
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
        }

        using var response = await SendAsync(request, serviceName, version, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
        {
            return cached with { CheckedAt = time.GetUtcNow() };
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                string.Create(CultureInfo.InvariantCulture, $"Could not read the local registry for '{serviceName}' version '{version}' (HTTP {(int)response.StatusCode})."));
        }

        var status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.EmptyResponse,
                $"The local registry for '{serviceName}' version '{version}' returned no document.", status);
        }

        KaleidoRegistry registry;
        try
        {
            registry = await response.Content.ReadFromJsonAsync<KaleidoRegistry>(KaleidoJsonOptions.Options, cancellationToken)
                ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.EmptyResponse,
                    $"The local registry for '{serviceName}' version '{version}' returned no document.", status);
        }
        catch (JsonException exception)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse,
                $"The local registry for '{serviceName}' version '{version}' returned malformed JSON.", status, exception);
        }

        if (registry.Processes is null || registry.Queryables is null || registry.Routes is null)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse,
                $"The local registry for '{serviceName}' version '{version}' returned incomplete collections.", status);
        }

        return new Cached(registry, response.Headers.ETag?.ToString(), time.GetUtcNow());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string serviceName, string version, CancellationToken cancellationToken)
    {
        try
        {
            return await clients.CreateClient(KaleidoHttpRegistryClient.ClientName).SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"Could not reach the local registry for '{serviceName}' version '{version}'.", innerException: exception);
        }
    }

    private sealed record Cached(KaleidoRegistry Registry, string? ETag, DateTimeOffset CheckedAt);
}

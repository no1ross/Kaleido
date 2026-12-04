using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Http.Client;

internal sealed class KaleidoLocalRegistryTargetResolver(
    IHttpClientFactory clients,
    IKaleidoTransportSelector selector,
    IKaleidoCorrelationContextAccessor correlation,
    KaleidoServiceOptions ownService,
    KaleidoClientOptions options,
    KaleidoLocalRegistryCacheState cache,
    TimeProvider time) : IKaleidoRegistryTargetResolver
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(30);
    private const int CacheLimit = 128;

    public async Task<KaleidoRegistryTarget> ResolveAsync(string serviceName, string? serviceVersion,
        IReadOnlyCollection<string> supportedTransports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(supportedTransports);
        if (!KaleidoServiceOptions.IsValidServiceName(serviceName)
            || (serviceVersion is not null && !KaleidoServiceOptions.IsValidServiceVersion(serviceVersion)))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                "Direct discovery requires a valid target service name and version.");
        }

        var matching = options.Targets.Where(target => string.Equals(target.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)
            && (serviceVersion is null || string.Equals(target.ServiceVersion, serviceVersion, StringComparison.Ordinal))).Take(2).ToArray();
        if (matching.Length != 1)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"Direct discovery requires one configured target for service '{serviceName}' version '{serviceVersion ?? "sole"}'.");
        }

        var version = matching[0].ServiceVersion;
        var origin = new Uri(matching[0].BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        var key = $"/{serviceName.ToLowerInvariant()}/{version}|{origin.AbsoluteUri}";
        var entry = cache.Entries.GetOrAdd(key, static _ => new KaleidoLocalRegistryCacheEntry());
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            var cached = entry.Value;
            if (cached is null || time.GetUtcNow() - cached.CheckedAt >= RefreshAfter)
            {
                cached = await FetchAsync(origin, serviceName, version, cached, cancellationToken);
                entry.Value = cached;
                EvictIfOverLimit(key);
            }

            var registry = cached.Registry;
            var published = registry.Routing[0];
            var transport = selector.Select(published.Transports, supportedTransports);
            if (transport is null || (string.Equals(transport.Transport, "http", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(transport.Http?.BasePath, "/", StringComparison.Ordinal)))
            {
                throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                    $"The local registry for '{serviceName}' version '{version}' did not publish the expected service route.");
            }

            return new KaleidoRegistryTarget(registry, new RegistryServiceAvailability
            {
                Service = registry.Services[0].Id,
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Routing = registry.Routing,
            }, transport, origin);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private void EvictIfOverLimit(string key)
    {
        if (cache.Entries.Count > CacheLimit
            && cache.Entries.Keys.FirstOrDefault(other => !string.Equals(other, key, StringComparison.Ordinal)) is { } evictedKey)
        {
            cache.Entries.TryRemove(evictedKey, out _);
        }
    }

    private async Task<CachedLocalRegistryDocument> FetchAsync(Uri origin, string serviceName, string version, CachedLocalRegistryDocument? cached, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "registry"));
        request.Headers.TryAddWithoutValidation(RegistryHttpContractHeaders.Version, RegistryContractNames.Version);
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

        RegistryDocument registry;
        try
        {
            registry = await response.Content.ReadFromJsonAsync<RegistryDocument>(KaleidoJsonOptions.Options, cancellationToken)
                ?? throw new KaleidoRegistryClientException(RegistryClientErrorCodes.EmptyResponse,
                    $"The local registry for '{serviceName}' version '{version}' returned no document.", status);
        }
        catch (JsonException exception)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse,
                $"The local registry for '{serviceName}' version '{version}' returned malformed JSON.", status, exception);
        }

        ValidateDocument(registry, serviceName, version, status);
        return new CachedLocalRegistryDocument(registry, response.Headers.ETag?.ToString(), time.GetUtcNow());
    }

    private static void ValidateDocument(RegistryDocument registry, string serviceName, string version, string status)
    {
        if (registry.Contract is null || !string.Equals(registry.Contract.Name, RegistryContractNames.Registry, StringComparison.Ordinal)
            || !string.Equals(registry.Contract.Version, RegistryContractNames.Version, StringComparison.Ordinal)
            || registry.Snapshot is null || registry.Diagnostics is null
            || registry.Services is not { Count: 1 } services || services[0]?.Id is not { } serviceId
            || !string.Equals(serviceId.Name, serviceName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(serviceId.Version, version, StringComparison.Ordinal)
            || services[0].Availability is null || services[0].Processes is null || services[0].Queryables is null
            || services[0].Processes.Any(process => process?.InitialSteps is null || process.Steps is null
                || process.Bindings is null || process.InitialSteps.Any(step => step is null)
                || process.Steps.Any(step => step is null || step.Inputs is null || step.Bindings is null))
            || services[0].Queryables.Any(queryable => queryable?.Views is null
                || queryable.Views.Any(view => view is null))
            || registry.Routing is not { Count: 1 } routes || routes[0]?.Service is not { } routeId
            || !string.Equals(routeId.Name, serviceName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(routeId.Version, version, StringComparison.Ordinal)
            || routes[0].Transports?.Any(transport => transport is null
                || string.IsNullOrWhiteSpace(transport.Transport)
                || (transport.Http is not null && !string.Equals(transport.Http.BasePath, "/", StringComparison.Ordinal))
                || (string.Equals(transport.Transport, "http", StringComparison.OrdinalIgnoreCase)
                    && transport.Http is null)) != false)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse,
                $"The local registry for '{serviceName}' version '{version}' returned an invalid V1 service route or catalog.", status);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string serviceName, string version, CancellationToken cancellationToken)
    {
        try
        {
            return await clients.CreateClient(KaleidoHttpRegistryClient.ClientName).SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or TaskCanceledException or Polly.ExecutionRejectedException)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"Could not reach the local registry for '{serviceName}' version '{version}'.", innerException: exception);
        }
    }

}

internal sealed class KaleidoLocalRegistryCacheState
{
    internal ConcurrentDictionary<string, KaleidoLocalRegistryCacheEntry> Entries { get; } = new(StringComparer.Ordinal);
}

internal sealed class KaleidoLocalRegistryCacheEntry
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal CachedLocalRegistryDocument? Value { get; set; }
}

internal sealed record CachedLocalRegistryDocument(RegistryDocument Registry, string? ETag, DateTimeOffset CheckedAt);

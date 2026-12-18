using System.Security.Cryptography;
using System.Text;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Yarp.ReverseProxy.Configuration;

namespace Kaleido.Registry.Router;

internal sealed partial class RegistryRouterProxyConfigProvider(
    IKaleidoRegistrySource source,
    IConfiguration configuration,
    KaleidoRegistryRouterOptions codeOptions,
    TimeProvider time,
    ILogger<RegistryRouterProxyConfigProvider> logger) : BackgroundService, IProxyConfigProvider, IRegistryHealthExpectations
{
    private readonly Lock _gate = new();
    private readonly List<ProxyConfig> _retired = [];
    private KaleidoRegistryRouterOptions? _settings = configuration.BindOptions(codeOptions).Snapshot();
    private RegistryDocument? _lastGood;
    private int _mapped;
    private string _key = string.Empty;
    private ProxyConfig _current = new([], []);

    public IProxyConfig GetConfig() => Volatile.Read(ref _current);

    bool IRegistryHealthExpectations.IsValid
    {
        get
        {
            lock (_gate)
            {
                return _settings is not null;
            }
        }
    }

    IReadOnlyCollection<(string ServiceName, string ServiceVersion)> IRegistryHealthExpectations.ApprovedServices
    {
        get
        {
            lock (_gate)
            {
                return _settings?.Targets.Select(x => (x.ServiceName, x.ServiceVersion)).ToArray() ?? [];
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        lock (_gate)
        {
            foreach (var retired in _retired)
            {
                retired.Dispose();
            }

            _current.Dispose();
        }
    }

    internal bool TryMap() => Interlocked.Exchange(ref _mapped, 1) == 0;

    internal bool ApprovedRoute(string? routeId, string? destination)
    {
        var current = GetConfig();
        var route = current.Routes.FirstOrDefault(item => string.Equals(item.RouteId, routeId, StringComparison.Ordinal));
        var cluster = current.Clusters.FirstOrDefault(item => string.Equals(item.ClusterId, route?.ClusterId, StringComparison.Ordinal));
        return destination is not null && cluster?.Destinations?.TryGetValue("approved", out var approved) == true
            && string.Equals(approved.Address, destination, StringComparison.Ordinal);
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            var document = await source.GetAsync(cancellationToken);
            if (document.Diagnostics.Errors.Count > 0 || document.Contract is not { Name: RegistryContractNames.Registry, Version: RegistryContractNames.Version })
            {
                return;
            }

            lock (_gate)
            {
                Publish(document, _settings);
                _lastGood = document;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogRefreshFailed(logger, exception);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var reload = ChangeToken.OnChange(configuration.GetReloadToken, Reload);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RefreshAsync(stoppingToken);
                KaleidoRegistryRouterOptions? settings;
                lock (_gate)
                {
                    settings = _settings;
                }

                await Task.Delay(settings?.RefreshInterval ?? codeOptions.RefreshInterval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
    }

    private void Reload()
    {
        KaleidoRegistryRouterOptions? updated;
        try
        {
            updated = configuration.BindOptions(codeOptions).Snapshot();
        }
        catch (KaleidoConfigurationException)
        {
            updated = null;
        }

        lock (_gate)
        {
            var previous = _settings;
            _settings = updated;
            if (updated is null && previous is not null)
            {
                LogConfigurationInvalid(logger);
            }
            if (_lastGood is { } document)
            {
                var unchanged = updated is null ? null : updated with
                {
                    Targets = [.. updated.Targets.Where(next => previous?.Targets.Any(old =>
                        string.Equals(old.ServiceName, next.ServiceName, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(old.ServiceVersion, next.ServiceVersion, StringComparison.Ordinal)
                        && string.Equals(old.BaseUrl, next.BaseUrl, StringComparison.Ordinal)) == true)],
                };
                Publish(document, unchanged);
            }
        }
    }

    private void Publish(RegistryDocument document, KaleidoRegistryRouterOptions? settings)
    {
        var routes = new List<RouteConfig>();
        var clusters = new List<ClusterConfig>();
        var keys = new List<string>();
        foreach (var target in settings?.Targets ?? [])
        {
            var service = document.Services.SingleOrDefault(item =>
                string.Equals(item.Id.Name, target.ServiceName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Id.Version, target.ServiceVersion, StringComparison.Ordinal));
            if (service is null)
            {
                continue;
            }

            var (selected, cluster) = BuildTarget(service, target);
            routes.AddRange(selected);
            if (cluster is not null)
            {
                clusters.Add(cluster);
                keys.AddRange(selected.Select(route => $"{route.RouteId}:{target.BaseUrl}"));
            }
        }

        var key = string.Join('\n', keys.Order(StringComparer.Ordinal));
        if (string.Equals(key, _key, StringComparison.Ordinal))
        {
            return;
        }

        _key = key;
        if (clusters.Exists(cluster => cluster.Destinations?.GetValueOrDefault("approved")?.Address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true))
        {
            LogPlaintextDestination(logger);
        }

        var next = new ProxyConfig(routes, clusters);
        var previous = Interlocked.Exchange(ref _current, next);
        _retired.Add(previous);
        previous.Signal();
    }

    private static (RouteConfig[] Routes, ClusterConfig? Cluster) BuildTarget(ServiceDefinition service, KaleidoRegistryRouterTargetOptions target)
    {
        var bindings = service.Processes.SelectMany(process => process.Bindings.Concat(process.Steps.SelectMany(step => step.Bindings)))
            .Concat(service.Queryables.SelectMany(queryable => queryable.Bindings.Concat(queryable.Views.SelectMany(view => view.Bindings))))
            .Where(SafeBinding)
            .DistinctBy(binding => (binding.Method, binding.Path));
        var clusterId = Key(target.ServiceName, target.ServiceVersion);
        var routes = bindings.Select(binding => new RouteConfig
        {
            RouteId = Key(target.ServiceName, target.ServiceVersion, binding.Method, binding.Path),
            ClusterId = clusterId,
            Match = new RouteMatch
            {
                Path = binding.Path,
                Methods = [binding.Method],
                Headers = [
                    new RouteHeader { Name = KaleidoTargetHeaders.ServiceName, Values = [target.ServiceName], IsCaseSensitive = true },
                    new RouteHeader { Name = KaleidoTargetHeaders.ServiceVersion, Values = [target.ServiceVersion], IsCaseSensitive = true },
                ],
            },
            Transforms = [
                new Dictionary<string, string>(StringComparer.Ordinal) { ["RequestHeaderRemove"] = KaleidoTargetHeaders.ServiceName },
                new Dictionary<string, string>(StringComparer.Ordinal) { ["RequestHeaderRemove"] = KaleidoTargetHeaders.ServiceVersion },
            ],
        }).ToArray();
        return (routes, routes.Length == 0 ? null : new ClusterConfig
        {
            ClusterId = clusterId,
            Destinations = new Dictionary<string, DestinationConfig>(StringComparer.Ordinal) { ["approved"] = new() { Address = target.BaseUrl } },
        });
    }

    private static bool SafeBinding(BindingDefinition binding)
    {
        if (binding.Method is not ("GET" or "POST") || binding.Path is not { } path)
        {
            return false;
        }

        if (!path.StartsWith("/processes/", StringComparison.Ordinal)
            && !path.StartsWith("/queryable/", StringComparison.Ordinal))
        {
            return false;
        }

        if (path.IndexOfAny(['%', '\\', '?', '#', '*']) >= 0
            || !path.Split('/').Skip(1).All(segment => segment.Length > 0 && segment is not ("." or "..")))
        {
            return false;
        }

        try
        {
            _ = RoutePatternFactory.Parse(path);
            return true;
        }
        catch (RoutePatternException)
        {
            return false;
        }
    }

    private static string Key(params string[] parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))));

    [LoggerMessage(Level = LogLevel.Warning, Message = "The combined Registry router could not refresh its authoritative view; previously approved routes remain until the next refresh.")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The combined Registry router has an approved HTTP destination. Caller credentials can travel in plaintext; use HTTPS outside a trusted local hop.")]
    private static partial void LogPlaintextDestination(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The combined Registry router configuration is invalid; all proxy routes are removed until it is corrected.")]
    private static partial void LogConfigurationInvalid(ILogger logger);
}

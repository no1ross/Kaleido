using Microsoft.Extensions.Primitives;
using Yarp.ReverseProxy.Configuration;

namespace Kaleido.Registry.Router;

internal sealed class ProxyConfig : IProxyConfig, IDisposable
{
    private readonly CancellationTokenSource _signal = new();

    public ProxyConfig(IReadOnlyList<RouteConfig> routes, IReadOnlyList<ClusterConfig> clusters)
    {
        Routes = routes;
        Clusters = clusters;
        ChangeToken = new CancellationChangeToken(_signal.Token);
    }

    public IReadOnlyList<RouteConfig> Routes { get; }

    public IReadOnlyList<ClusterConfig> Clusters { get; }

    public string RevisionId { get; } = Guid.NewGuid().ToString("N");

    public IChangeToken ChangeToken { get; }

    public void Signal() => _signal.Cancel();

    public void Dispose() => _signal.Dispose();
}

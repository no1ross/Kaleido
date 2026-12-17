using Yarp.ReverseProxy.Configuration;

namespace Kaleido.Registry.Router.FunctionalTests;

internal sealed class HeldProxyConfigProvider : IProxyConfigProvider, IDisposable
{
    private readonly List<ProxyConfig> retired = [];
    private ProxyConfig current = new([], []);

    public IProxyConfig GetConfig() => Volatile.Read(ref current);

    public void Publish(IProxyConfig snapshot)
    {
        var next = new ProxyConfig(snapshot.Routes, snapshot.Clusters);
        var previous = Interlocked.Exchange(ref current, next);
        retired.Add(previous);
        previous.Signal();
    }

    public void Dispose()
    {
        foreach (var snapshot in retired)
        {
            snapshot.Dispose();
        }

        current.Dispose();
    }
}

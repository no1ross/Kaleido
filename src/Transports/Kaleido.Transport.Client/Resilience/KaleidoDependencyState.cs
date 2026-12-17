using System.Collections.Concurrent;
using System.Net;
using Polly.CircuitBreaker;

namespace Kaleido.Transport.Client.Resilience;

internal sealed class KaleidoDependencyState
{
    private readonly ConcurrentDictionary<string, bool> _calls = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CircuitBreakerStateProvider> _circuits = new(StringComparer.OrdinalIgnoreCase);

    internal void Observe(Uri? uri, HttpStatusCode status)
    {
        if (uri is not null)
        {
            _calls[uri.GetLeftPart(UriPartial.Authority)] = status is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
                && (int)status < 500;
        }
    }

    internal void Failed(Uri? uri)
    {
        if (uri is not null)
        {
            _calls[uri.GetLeftPart(UriPartial.Authority)] = false;
        }
    }

    internal void Track(string instance, CircuitBreakerStateProvider provider) => _circuits[instance] = provider;

    internal void Untrack(string instance, CircuitBreakerStateProvider provider) =>
        ((ICollection<KeyValuePair<string, CircuitBreakerStateProvider>>)_circuits)
            .Remove(new KeyValuePair<string, CircuitBreakerStateProvider>(instance, provider));

    internal bool? Available(Uri uri, bool resilienceEnabled)
    {
        if (resilienceEnabled)
        {
            foreach (var (instance, provider) in _circuits)
            {
                if (instance.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                {
                    if (provider.CircuitState is CircuitState.Open or CircuitState.Isolated)
                    {
                        return false;
                    }

                    if (provider.CircuitState == CircuitState.HalfOpen)
                    {
                        return null;
                    }
                }
            }
        }

        return _calls.TryGetValue(uri.GetLeftPart(UriPartial.Authority), out var available) ? available : null;
    }
}

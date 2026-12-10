using System.Collections.Concurrent;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Grpc.Client;

internal sealed class KaleidoGrpcTargetCache : IDisposable
{
    internal ConcurrentDictionary<string, KaleidoGrpcTargetCacheEntry> Entries { get; } = new(StringComparer.Ordinal);

    public void Dispose()
    {
        foreach (var entry in Entries.Values)
        {
            entry.Reader?.Dispose();
            entry.Channel?.Dispose();
            entry.Gate.Dispose();
        }
    }
}

internal sealed class KaleidoGrpcTargetCacheEntry
{
    internal SemaphoreSlim Gate { get; } = new(1, 1);

    internal GrpcChannel? Channel { get; set; }

    internal KaleidoLocalRegistryGrpcClient? Reader { get; set; }

    internal RegistryDocument? Document { get; set; }

    internal DateTimeOffset CheckedAt { get; set; }
}

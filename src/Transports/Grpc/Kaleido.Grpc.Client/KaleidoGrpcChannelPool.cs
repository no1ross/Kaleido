using Grpc.Net.Client;
using Kaleido.Exceptions;

namespace Kaleido.Grpc.Client;

internal interface IKaleidoGrpcChannelPool
{
    GrpcChannel ForOrigin(Uri trustedOrigin);
}

internal sealed class KaleidoGrpcChannelPool(Func<Uri, GrpcChannel> createChannel) : IKaleidoGrpcChannelPool, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Uri, GrpcChannel> _channels = [];
    private bool _disposed;

    public GrpcChannel ForOrigin(Uri trustedOrigin)
    {
        ArgumentNullException.ThrowIfNull(trustedOrigin);
        lock (_gate)
        {
            if (_disposed)
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "The gRPC channel pool has been disposed.");
            }

            if (!_channels.TryGetValue(trustedOrigin, out var channel))
            {
                channel = Verify(createChannel(trustedOrigin), trustedOrigin);
                _channels.Add(trustedOrigin, channel);
            }

            return channel;
        }
    }

    internal static GrpcChannel Verify(GrpcChannel? channel, Uri trustedOrigin)
    {
        ArgumentNullException.ThrowIfNull(trustedOrigin);
        if (channel is null)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "The host's gRPC channel factory returned null.");
        }

        if (!string.Equals(channel.Target, trustedOrigin.Authority, StringComparison.OrdinalIgnoreCase))
        {
            channel.Dispose();
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "The host's gRPC channel authority does not match the approved origin.");
        }

        return channel;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var channel in _channels.Values)
            {
                channel.Dispose();
            }

            _channels.Clear();
        }
    }
}

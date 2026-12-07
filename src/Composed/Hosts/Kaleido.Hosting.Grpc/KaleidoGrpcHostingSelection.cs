namespace Kaleido.Hosting.Grpc;

internal sealed class KaleidoGrpcHostingSelection(bool process, bool queryable)
{
    private int _mapped;

    public bool Process { get; } = process;

    public bool Queryable { get; } = queryable;

    public void MarkMapped()
    {
        if (Interlocked.Exchange(ref _mapped, 1) != 0)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "MapKaleidoGrpc() can be called only once for this service host.");
        }
    }
}

using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Kaleido.Registry.Grpc.V1;

namespace Kaleido.Registry.Grpc.Client;

/// <summary>Reads one explicitly selected service version's local V1 Registry over a caller-configured gRPC channel.</summary>
public sealed class KaleidoLocalRegistryGrpcClient : IDisposable
{
    private readonly KaleidoLocalRegistry.KaleidoLocalRegistryClient _client;
    private readonly RegistryV1ProtoMapper _mapper = new();
    private readonly ServiceReference _target;
    private readonly Uri? _origin;
    private readonly IKaleidoGrpcResilience? _resilience;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RegistryDocument? _cached;

    /// <summary>Creates a direct reader for a trusted channel and one pinned service version.</summary>
    /// <param name="channel">The host-owned channel, including its approved destination and app-only credentials; this reader does not dispose it.</param>
    /// <param name="target">The exact service and version expected from that destination.</param>
    public KaleidoLocalRegistryGrpcClient(GrpcChannel channel, ServiceReference target)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(target.Name) || string.IsNullOrWhiteSpace(target.Version))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A direct gRPC Registry reader requires a nonempty service name and exact version.");
        }
        _client = new KaleidoLocalRegistry.KaleidoLocalRegistryClient(channel);
        _target = target;
    }

    internal KaleidoLocalRegistryGrpcClient(GrpcChannel channel, ServiceReference target, Uri approvedOrigin,
        IKaleidoGrpcResilience resilience) : this(channel, target)
    {
        ArgumentNullException.ThrowIfNull(approvedOrigin);
        ArgumentNullException.ThrowIfNull(resilience);
        _origin = approvedOrigin;
        _resilience = resilience;
    }

    /// <summary>Reads the full local catalog, reusing a previously verified snapshot when its revision is unchanged.</summary>
    /// <param name="cancellationToken">Cancels the gRPC read.</param>
    /// <returns>The verified Registry V1 document for the pinned service version.</returns>
    public async Task<RegistryDocument> ReadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var answer = await ReadReplyAsync(cancellationToken);
            if (answer.NotModified)
            {
                if (_cached is null || answer.Document is not null ||
                    !string.Equals(answer.Revision, _cached.Snapshot.Revision, StringComparison.Ordinal))
                {
                    throw InvalidResponse();
                }

                return _cached;
            }

            if (answer.Document is null)
            {
                throw new KaleidoRegistryClientException(RegistryClientErrorCodes.EmptyResponse,
                    $"The local gRPC Registry for '{_target.Name}' version '{_target.Version}' returned no document.");
            }

            RegistryDocument document;
            try
            {
                document = _mapper.FromWire(answer.Document);
            }
            catch (Exception failure) when (failure is FormatException or KaleidoFrameworkException)
            {
                throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse,
                    $"The local gRPC Registry for '{_target.Name}' version '{_target.Version}' returned an invalid V1 document.",
                    innerException: failure);
            }

            Validate(document, answer.Revision);
            _cached = document;
            return document;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Releases this reader's synchronization gate; the caller still owns the channel.</summary>
    public void Dispose() => _gate.Dispose();

    private async Task<RegistryReadReply> ReadReplyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var request = new RegistryReadRequest
            {
                ContractVersion = RegistryContractNames.Version,
                Revision = _cached?.Snapshot.Revision ?? string.Empty,
            };
            return _resilience is not null && _origin is { } origin
                ? await _resilience.ExecuteAsync(token => _client.ReadAsync(request, cancellationToken: token).ResponseAsync,
                    _target.Name, _target.Version, origin, keyedWrite: false, inProgressCode: null, cancellationToken)
                : await _client.ReadAsync(request, cancellationToken: cancellationToken);
        }
        catch (RpcException failure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RequestFailed,
                $"Could not read the local gRPC Registry for '{_target.Name}' version '{_target.Version}'.",
                failure.StatusCode.ToString(), failure);
        }
    }

    private void Validate(RegistryDocument document, string revision)
    {
        if (document.Contract is not { Name: RegistryContractNames.Registry, Version: RegistryContractNames.Version }
            || document.Services is not { Count: 1 } services
            || services[0]?.Id is not { } id
            || !string.Equals(id.Name, _target.Name, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(id.Version, _target.Version, StringComparison.Ordinal)
            || document.Routing is not { Count: 1 } routes
            || routes[0]?.Service is not { } route
            || !string.Equals(route.Name, _target.Name, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(route.Version, _target.Version, StringComparison.Ordinal)
            || document.Snapshot is null || document.Diagnostics is null
            || !string.Equals(document.Snapshot.Revision ?? string.Empty, revision, StringComparison.Ordinal))
        {
            throw InvalidResponse();
        }
    }

    private KaleidoRegistryClientException InvalidResponse() => new(RegistryClientErrorCodes.InvalidResponse,
        $"The local gRPC Registry for '{_target.Name}' version '{_target.Version}' returned a mismatched V1 document or revision.");
}

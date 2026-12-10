using System.Net.Http.Headers;
using Grpc.Core;
using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Client;
using Kaleido.Registry.Grpc.V1;
using Microsoft.Extensions.DependencyInjection;
using ProtoRegistry = Kaleido.Registry.Grpc.V1.KaleidoControlRegistry;

namespace Kaleido.Registry.Grpc.Client;

internal sealed class KaleidoGrpcRegistryClient(
    [FromKeyedServices(RegistryGrpcClientNames.ChannelKey)] GrpcChannel channel,
    IKaleidoGrpcCredentialStamper credentials,
    IKaleidoGrpcResilience resilience,
    RegistryGrpcGatewayOrigin gateway) : IKaleidoRegistryClient
{
    private readonly ProtoRegistry.KaleidoControlRegistryClient _client = new(channel);
    private readonly RegistryV1ProtoMapper _mapper = new();

    public Task<KaleidoRegistryDocument<RegistryDocument>> GetRegistryAsync(string? etag, CancellationToken cancellationToken) =>
        ReadRegistryAsync(etag, forCaller: true, cancellationToken);

    public Task<KaleidoRegistryDocument<RegistryDocument>> GetCapabilitiesAsync(string? etag, CancellationToken cancellationToken) =>
        ReadRegistryAsync(etag, forCaller: false, cancellationToken);

    public async Task<KaleidoRegistryDocument<RegistryAvailabilityDocument>> GetAvailabilityAsync(string? etag, CancellationToken cancellationToken)
    {
        var request = ReadRequest(etag);
        var headers = await credentials.ServiceAsync(cancellationToken);
        var answer = await ReadAsync(token => _client.GetAvailabilityAsync(request, headers,
            cancellationToken: token).ResponseAsync, cancellationToken);

        if (answer.NotModified)
        {
            VerifyUnchanged(answer.Revision, answer.Document, etag);
            return new(Value: null, ETag: etag, NotModified: true);
        }

        var wire = Require(answer.Document);
        var document = Decode(() => _mapper.FromWire(wire));
        VerifyContract(document.Contract, answer.Revision, document.Snapshot.Revision);
        return new(document, ETag(answer.Revision), NotModified: false);
    }

    public async Task<RegistryLease> RegisterAsync(RegistryRegistration registration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registration);
        RequireContract(registration.Contract);
        var headers = await credentials.ServiceAsync(cancellationToken);
        var wire = await CallAsync(() => _client.RegisterAsync(_mapper.ToWire(registration), headers,
            cancellationToken: cancellationToken).ResponseAsync, cancellationToken);
        var lease = Decode(() => _mapper.FromWire(wire));
        VerifyContract(lease.Contract);
        if (lease.InstanceId != registration.InstanceId || lease.HeartbeatIntervalMilliseconds <= 0)
        {
            throw InvalidResponse();
        }

        return lease;
    }

    public async Task<RegistryLease?> HeartbeatAsync(Guid instanceId, RegistryHeartbeat heartbeat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        RequireContract(heartbeat.Contract);
        var headers = await credentials.ServiceAsync(cancellationToken);
        try
        {
            var wire = await _client.HeartbeatAsync(_mapper.ToWire(heartbeat, instanceId), headers,
                cancellationToken: cancellationToken);
            var lease = Decode(() => _mapper.FromWire(wire));
            VerifyContract(lease.Contract);
            return lease.InstanceId == instanceId ? lease : throw InvalidResponse();
        }
        catch (RpcException failure) when (failure.StatusCode == StatusCode.NotFound && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (RpcException failure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw RemoteFailure(failure);
        }
    }

    public async Task DeregisterAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        var headers = await credentials.ServiceAsync(cancellationToken);
        await CallAsync(() => _client.DeregisterAsync(_mapper.ToWire(Contract(), instanceId), headers,
            cancellationToken: cancellationToken).ResponseAsync, cancellationToken);
    }

    private async Task<KaleidoRegistryDocument<RegistryDocument>> ReadRegistryAsync(string? etag, bool forCaller, CancellationToken cancellationToken)
    {
        var request = ReadRequest(etag);
        var headers = forCaller ? await credentials.ForCallerAsync(cancellationToken) : await credentials.ServiceAsync(cancellationToken);
        var answer = await ReadAsync(token => forCaller
            ? _client.GetRegistryAsync(request, headers, cancellationToken: token).ResponseAsync
            : _client.GetCapabilitiesAsync(request, headers, cancellationToken: token).ResponseAsync,
            cancellationToken);

        if (answer.NotModified)
        {
            VerifyUnchanged(answer.Revision, answer.Document, etag);
            return new(Value: null, ETag: etag, NotModified: true);
        }

        var wire = Require(answer.Document);
        var document = Decode(() => _mapper.FromWire(wire));
        VerifyContract(document.Contract, answer.Revision, document.Snapshot.Revision);
        return new(document, ETag(answer.Revision), NotModified: false);
    }

    private static RegistryReadRequest ReadRequest(string? etag) => new()
    {
        ContractVersion = RegistryContractNames.Version,
        Revision = etag is null ? string.Empty : Revision(etag),
    };

    private static string Revision(string etag)
    {
        if (etag.Length is < 5 or > 256 || !EntityTagHeaderValue.TryParse(etag, out var parsed)
            || !parsed.IsWeak || !string.Equals(parsed.ToString(), etag, StringComparison.Ordinal))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse, "A Registry revision must be a weak ETag.");
        }

        return parsed.Tag[1..^1];
    }

    private static string? ETag(string revision) => string.IsNullOrEmpty(revision) ? null : $"W/\"{revision}\"";

    private static void VerifyUnchanged(string revision, object? document, string? etag)
    {
        if (etag is null || document is not null || !string.Equals(revision, Revision(etag), StringComparison.Ordinal))
        {
            throw InvalidResponse();
        }
    }

    private static T Require<T>(T? value) where T : class => value ?? throw new KaleidoRegistryClientException(
        RegistryClientErrorCodes.EmptyResponse, "The central gRPC Registry returned no required V1 document.");

    private Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> send, CancellationToken cancellationToken) =>
        CallAsync(() => resilience.ExecuteAsync(send, "registry-control", RegistryContractNames.Version,
            gateway.Origin, keyedWrite: false, inProgressCode: null, cancellationToken), cancellationToken);

    private static async Task<T> CallAsync<T>(Func<Task<T>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await send();
        }
        catch (RpcException failure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw RemoteFailure(failure);
        }
    }

    private static T Decode<T>(Func<T> convert)
    {
        try
        {
            return convert();
        }
        catch (Exception failure) when (failure is FormatException or KaleidoFrameworkException)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse,
                "The central gRPC Registry returned invalid V1 protobuf fields.", innerException: failure);
        }
    }

    private static RegistryContractDescriptor Contract() => new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };

    private static void RequireContract(RegistryContractDescriptor? contract)
    {
        if (contract is not { Name: RegistryContractNames.Registry, Version: RegistryContractNames.Version })
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.InvalidResponse, "The Registry request must pin V1.");
        }
    }

    private static void VerifyContract(RegistryContractDescriptor? contract, string? revision = null, string? snapshotRevision = null)
    {
        if (contract is not { Name: RegistryContractNames.Registry, Version: RegistryContractNames.Version }
            || (revision is not null && !string.Equals(revision, snapshotRevision, StringComparison.Ordinal)))
        {
            throw InvalidResponse();
        }
    }

    private static KaleidoRegistryClientException InvalidResponse() => new(
        RegistryClientErrorCodes.InvalidResponse, "The central gRPC Registry returned an invalid V1 response or revision.");

    private static KaleidoRegistryClientException RemoteFailure(RpcException failure) => new(
        RegistryClientErrorCodes.RequestFailed, "The central gRPC Registry request failed.", failure.StatusCode.ToString(), failure);
}

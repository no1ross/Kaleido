using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;
using Kaleido.Process.Grpc.V1;
using ProtoProcess = Kaleido.Process.Grpc.V1.KaleidoProcess;

namespace Kaleido.Process.Grpc.Client;

internal sealed class KaleidoGrpcProcessorClient(
    string serviceName,
    string? serviceVersion,
    IKaleidoRegistryTargetResolver targets,
    ProcessGrpcChannelFactory channels,
    IKaleidoGrpcChannelPool pool,
    IKaleidoGrpcResilience resilience,
    IKaleidoGrpcCredentialStamper credentials,
    IProcessV1ProtoMapper mapper,
    IKaleidoCorrelationContextAccessor correlation,
    IKaleidoGrpcCorrelation grpcCorrelation,
    KaleidoServiceOptions localServiceOptions) : IKaleidoProcessorClient
{
    private const int MaxDynamicValueBytes = 65_536;
    private static readonly string Service = ProtoProcess.Descriptor.FullName;
    private static readonly string ExecuteMethod = Method("Execute");
    private static readonly string StateMethod = Method("GetState");

    public async Task<ProcessStateSnapshot?> GetProcessStateAsync(Guid processId, CancellationToken cancellationToken)
    {
        var (published, target) = await ProcessorAsync(cancellationToken);
        RequireBinding(published.Bindings, "state", StateMethod);
        var headers = await HeadersAsync(target, processId, cancellationToken);
        var origin = Origin(target);
        var channel = pool.ForOrigin(origin);
        try
        {
            var reply = await resilience.ExecuteAsync(token => new ProtoProcess.KaleidoProcessClient(channel)
                .GetStateAsync(new ProcessStateRequestV1 { ProcessId = processId.ToString("D") }, headers,
                    cancellationToken: token).ResponseAsync, target.Service.Service.Name, target.Service.Service.Version,
                origin, keyedWrite: false, inProgressCode: null, cancellationToken);
            var snapshot = reply.Snapshot is { } wire ? mapper.FromWire(wire)
                : throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch, "The remote Process gRPC state response was empty.");
            RequireVersion(snapshot.ServiceVersion, target.Service.Service.Version);
            return snapshot;
        }
        catch (RpcException failure) when (failure.StatusCode == StatusCode.NotFound && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (RpcException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    public async Task<ProcessResult> ExecuteAsync(ProcessRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = idempotencyKey ?? Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200 || key.Any(char.IsControl))
        {
            throw new KaleidoValidationException(ProcessorErrorCodes.InvalidIdempotencyKey, "Provide one bounded Process idempotency key.");
        }

        var (published, target) = await ProcessorAsync(cancellationToken);
        RequireBinding(published.Bindings, "execute", ExecuteMethod);
        foreach (var step in request.Processor.Steps)
        {
            var matches = published.Steps.Where(candidate => string.Equals(candidate.Id, step.Key, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matches.Length != 1)
            {
                throw Missing("step", step.Key);
            }

            RequireBinding(matches[0].Bindings, "execute", ExecuteMethod);
        }

        var wire = new ProcessExecuteRequestV1 { IdempotencyKey = key };
        if (request.ProcessId is { } id)
        {
            wire.ProcessId = id.ToString("D");
        }
        foreach (var step in request.Processor.Steps)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(step.Value, ProcessGrpcJsonOptions.Options);
            if (bytes.Length > MaxDynamicValueBytes)
            {
                throw new KaleidoValidationException(ProcessorErrorCodes.InvalidRequest,
                    $"Step '{step.Key}' exceeds the bounded gRPC dynamic-value limit.");
            }

            wire.Steps.Add(new ProcessStepInputV1 { StepName = step.Key, InputJson = ByteString.CopyFrom(bytes) });
        }

        var headers = await HeadersAsync(target, request.ProcessId, cancellationToken);
        var origin = Origin(target);
        var channel = pool.ForOrigin(origin);
        try
        {
            var reply = await resilience.ExecuteAsync(token => new ProtoProcess.KaleidoProcessClient(channel)
                .ExecuteAsync(wire, headers, cancellationToken: token).ResponseAsync,
                target.Service.Service.Name, target.Service.Service.Version, origin,
                keyedWrite: true, inProgressCode: ProcessorErrorCodes.IdempotencyInProgress, cancellationToken);
            var result = reply.Result is { } response ? mapper.FromWire(response)
                : throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch, "The remote Process gRPC result was empty.");
            RequireVersion(result.ServiceVersion, target.Service.Service.Version);
            return result;
        }
        catch (RpcException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    public Task<ProcessResult> ExecuteStepAsync<TStep>(TStep processStep, Guid? processId, string? idempotencyKey,
        CancellationToken cancellationToken) where TStep : class =>
        ExecuteStepAsync(typeof(TStep).Name, processStep, processId, idempotencyKey, cancellationToken);

    public Task<ProcessResult> ExecuteStepAsync(string stepName, object processStep, Guid? processId,
        string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        ArgumentNullException.ThrowIfNull(processStep);
        return ExecuteAsync(new ProcessRequest
        {
            ProcessId = processId,
            Processor = new ProcessorRequest
            {
                Steps = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    [stepName] = processStep,
                },
            },
        }, idempotencyKey, cancellationToken);
    }

    private async Task<(ProcessDefinition Published, KaleidoRegistryTarget Target)> ProcessorAsync(CancellationToken cancellationToken)
    {
        var target = await targets.ResolveAsync(serviceName, serviceVersion, ["grpc"], cancellationToken);
        if (!string.Equals(target.Transport.Transport, "grpc", StringComparison.Ordinal) || target.Transport.Http is not null)
        {
            throw Missing("gRPC route", serviceName);
        }

        var services = target.Registry.Services.Where(candidate =>
            string.Equals(candidate.Id.Name, target.Service.Service.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(candidate.Id.Version, target.Service.Service.Version, StringComparison.Ordinal)).Take(2).ToArray();
        if (services.Length != 1 || (serviceVersion is not null
            && !string.Equals(serviceVersion, target.Service.Service.Version, StringComparison.Ordinal)))
        {
            throw Missing("service", serviceName);
        }

        var processes = services[0].Processes.Where(process => string.Equals(process.Id, serviceName, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return processes.Length == 1 ? (processes[0], target) : throw Missing("processor", serviceName);
    }

    private static void RequireBinding(IReadOnlyList<BindingDefinition> bindings, string operation, string method)
    {
        var matches = bindings.Where(binding => string.Equals(binding.Transport, "grpc", StringComparison.Ordinal)
            && string.Equals(binding.Operation, operation, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Http is not null
            || !string.Equals(matches[0].Grpc?.Service, Service, StringComparison.Ordinal)
            || !string.Equals(matches[0].Grpc?.Method, method, StringComparison.Ordinal))
        {
            throw Missing("Process gRPC method", method);
        }
    }

    private static string Method(string name) => ProtoProcess.Descriptor.Methods.Single(method =>
        string.Equals(method.Name, name, StringComparison.Ordinal)).Name;

    private async Task<Metadata> HeadersAsync(KaleidoRegistryTarget target, Guid? processId, CancellationToken cancellationToken)
    {
        var headers = await credentials.ForCallerAsync(cancellationToken);
        foreach (var entry in grpcCorrelation.Stamp(correlation.Current, localServiceOptions.ServiceName, processId))
        {
            headers.Add(entry);
        }

        if (target.Origin is null)
        {
            headers.Add(KaleidoGrpcMetadataNames.TargetService, target.Service.Service.Name);
            headers.Add(KaleidoGrpcMetadataNames.TargetVersion, target.Service.Service.Version);
        }

        return headers;
    }

    private Uri Origin(KaleidoRegistryTarget target) =>
        target.Origin ?? channels.Gateway ?? throw Missing("configured gateway", serviceName);

    private static void RequireVersion(string? actual, string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new KaleidoFrameworkException(FrameworkErrorCodes.TypeMismatch,
                "The remote Process gRPC response did not match the pinned service version.");
        }
    }

    private static KaleidoRegistryClientException Missing(string part, string name) => new(
        RegistryClientErrorCodes.RouteUnavailable, $"The pinned Registry does not publish one valid {part} '{name}' for Process gRPC.");
}

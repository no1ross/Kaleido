using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Process.Http.Client;

internal sealed class KaleidoProcessorClient(
    string serviceName,
    string? serviceVersion,
    IKaleidoRegistryTargetResolver targets,
    IHttpClientFactory httpClientFactory,
    IKaleidoInboundCallerAccessor inboundCaller,
    IKaleidoCorrelationContextAccessor correlation,
    KaleidoServiceOptions serviceOptions)
    : IKaleidoProcessorClient
{
    internal const string ClientName = "kaleido-process";

    public async Task<ProcessStateSnapshot?> GetProcessStateAsync(Guid processId, CancellationToken cancellationToken)
    {
        var (published, target) = await ProcessorAsync(cancellationToken);
        var path = target.Transport.ProcessState(OperationPath(published.Bindings, target.Transport, "state", "GET"), processId);
        using var request = new HttpRequestMessage(HttpMethod.Get, RequestUri(path, target));
        Stamp(request, correlation.Current, target);
        using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await response.ToClientFailureAsync($"Process state request for '{processId}' failed", cancellationToken);
        }

        var snapshot = await response.Content.ReadFromJsonAsync<ProcessStateSnapshot>(KaleidoJsonOptions.Options, cancellationToken)
            ?? throw new KaleidoHttpClientException(HttpClientErrorCodes.EmptyResponse,
                $"Process state request for '{processId}' succeeded but returned no payload.", response.StatusCode);
        RequireVersion(snapshot.ServiceVersion, target.Service.Service.Version);
        return snapshot;
    }

    public async Task<ProcessResult> ExecuteAsync(ProcessRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (published, target) = await ProcessorAsync(cancellationToken);
        var path = OperationPath(published.Bindings, target.Transport, "execute", "POST");
        var body = new ExecuteProcessRequest
        {
            Steps = [.. request.Processor.Steps.Select(step => new ProcessStepRequest
            {
                StepName = step.Key,
                Request = JsonSerializer.SerializeToElement(step.Value, KaleidoJsonOptions.Options),
            })],
        };
        return await ExecuteAsync(path, body, request.ProcessId, idempotencyKey, target, "Process execute request", cancellationToken);
    }

    public Task<ProcessResult> ExecuteStepAsync<TStep>(TStep processStep, Guid? processId, string? idempotencyKey, CancellationToken cancellationToken)
        where TStep : class
    {
        ArgumentNullException.ThrowIfNull(processStep);
        return ExecuteStepCoreAsync(typeof(TStep).Name, new ExecuteStepRequest<TStep> { ProcessStep = processStep }, processId, idempotencyKey, cancellationToken);
    }

    public Task<ProcessResult> ExecuteStepAsync(string stepName, object processStep, Guid? processId, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        ArgumentNullException.ThrowIfNull(processStep);
        return ExecuteStepCoreAsync(stepName, new ExecuteStepRequest<object> { ProcessStep = processStep }, processId, idempotencyKey, cancellationToken);
    }

    private async Task<ProcessResult> ExecuteStepCoreAsync(string stepName, object body, Guid? processId, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var (published, target) = await ProcessorAsync(cancellationToken);
        var steps = published.Steps.Where(x => string.Equals(x.Id, stepName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (steps.Length != 1)
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Registry does not publish one step '{stepName}' on service '{serviceName}' version '{target.Service.Service.Version}'.");
        }

        var path = OperationPath(steps[0].Bindings, target.Transport, "execute", "POST", stepRoute: true);
        return await ExecuteAsync(path, body, processId, idempotencyKey, target, $"Process step '{stepName}' request", cancellationToken);
    }

    private async Task<ProcessResult> ExecuteAsync(string path, object body, Guid? processId, string? idempotencyKey, KaleidoRegistryTarget target, string description, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RequestUri(path, target))
        {
            Content = JsonContent.Create(body, body.GetType(), options: KaleidoJsonOptions.Options),
        };
        var key = idempotencyKey ?? Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200 || key.Any(char.IsControl))
        {
            throw new ArgumentException("The logical idempotency key must be nonempty, at most 200 characters and contain no control characters.", nameof(idempotencyKey));
        }

        request.Headers.TryAddWithoutValidation(KaleidoIdempotencyHeaders.IdempotencyKey, key);
        Stamp(request, correlation.Current with { ProcessId = processId }, target, processId);
        using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw await response.ToClientFailureAsync($"{description} failed", cancellationToken);
        }

        var result = await response.Content.ReadFromJsonAsync<ProcessResult>(KaleidoJsonOptions.Options, cancellationToken)
            ?? throw new KaleidoHttpClientException(HttpClientErrorCodes.EmptyResponse,
                $"{description} succeeded but returned no payload.", response.StatusCode);
        RequireVersion(result.ServiceVersion, target.Service.Service.Version);
        return result;
    }

    private void Stamp(HttpRequestMessage request, KaleidoCorrelationContext context, KaleidoRegistryTarget target, Guid? explicitProcessId = null)
    {
        request.Options.Set(KaleidoClientCallLoggingHandler.TargetService, target.Service.Service.Name);
        if (target.Origin is null)
        {
            request.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, target.Service.Service.Name);
            request.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceVersion, target.Service.Service.Version);
        }

        if (inboundCaller.IsInboundRequest)
        {
            request.Options.Set(KaleidoCallContext.Key, KaleidoCallContext.ForCaller(inboundCaller.Principal, inboundCaller.Credential));
        }
        else
        {
            KaleidoCallContext.MarkServiceOwn(request);
        }

        request.StampKaleidoCorrelation(context, explicitProcessId, serviceOptions.ServiceName);
    }

    private static Uri RequestUri(string path, KaleidoRegistryTarget target) =>
        target.Origin is { } origin
            ? new Uri(origin, path.TrimStart('/'))
            : new Uri(path.TrimStart('/'), UriKind.Relative);

    private async Task<(ProcessDefinition Published, KaleidoRegistryTarget Target)> ProcessorAsync(CancellationToken cancellationToken)
    {
        var target = await targets.ResolveAsync(serviceName, serviceVersion, ["http"], cancellationToken);
        var services = target.Registry.Services.Where(x =>
            string.Equals(x.Id.Name, serviceName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Id.Version, target.Service.Service.Version, StringComparison.Ordinal)).Take(2).ToArray();
        if (services.Length != 1 || !string.Equals(target.Service.Service.Name, serviceName, StringComparison.OrdinalIgnoreCase)
            || (serviceVersion is not null && !string.Equals(serviceVersion, target.Service.Service.Version, StringComparison.Ordinal)))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Registry does not publish one service '{serviceName}' version '{target.Service.Service.Version}'.");
        }

        var processes = services[0].Processes.Where(x => string.Equals(x.Id, serviceName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return processes.Length == 1
            ? (processes[0], target)
            : throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Registry does not publish one processor on service '{serviceName}' version '{target.Service.Service.Version}'.");
    }

    private static string OperationPath(IReadOnlyList<BindingDefinition> bindings, TransportRouteDefinition route, string operation, string method, bool stepRoute = false)
    {
        var paths = bindings.Where(x => string.Equals(x.Transport, "http", StringComparison.Ordinal)
                && string.Equals(x.Operation, operation, StringComparison.Ordinal)
                && x.Http is not null && string.Equals(x.Http.Method, method, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return paths.Length == 1
            ? route.RequirePath(paths[0].Http?.Path, operation, method, stepRoute)
            : throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The hydrated Registry does not publish exactly one {method} {operation} operation for this Process capability.");
    }

    private static void RequireVersion(string? actual, string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new KaleidoRegistryClientException(RegistryClientErrorCodes.RouteUnavailable,
                $"The Process response did not come from the selected service version '{expected}'.");
        }
    }
}

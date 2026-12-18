using System.Text.Json;

namespace Kaleido.Transport.Client.Pipeline;

internal static class KaleidoHttpCorrelationStamper
{
    internal static void StampKaleidoCorrelation(this HttpRequestMessage request, KaleidoCorrelationContext context, Guid? explicitProcessId = null, string? localServiceName = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (context.RequestId.Sanitize() is { } requestId)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.RequestId, requestId);
        }

        if (localServiceName is { Length: > 0 and <= 128 } serviceName
            && serviceName.All(c => !char.IsControl(c) && !char.IsWhiteSpace(c)))
        {
            var chain = context.CallerChain
                .Where(part => part is { Length: > 0 and <= 128 } && part.All(c => !char.IsControl(c) && !char.IsWhiteSpace(c)))
                .TakeLast(15)
                .Append(serviceName)
                .ToList();
            var value = JsonSerializer.Serialize(chain);
            while (value.Length > 1024 && chain.Count > 1)
            {
                chain.RemoveAt(0);
                value = JsonSerializer.Serialize(chain);
            }

            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.CallerChain, value);
        }

        if (context.Origin.Sanitize() is { } origin)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.Origin, origin);
        }

        if (context.OriginTool.Sanitize() is { } originTool)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.OriginTool, originTool);
        }

        if ((explicitProcessId ?? KaleidoProcessForwarding.CurrentProcessId ?? context.ProcessId) is { } processId)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.ProcessId, processId.ToString("D"));
        }

        if (context.ExecutingStepName.Sanitize() is { } step && localServiceName?.Sanitize() is { } service)
        {
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.CallingProcessor, service);
            request.Headers.TryAddWithoutValidation(KaleidoCorrelationHeaders.CallingStep, step);
        }
    }
}

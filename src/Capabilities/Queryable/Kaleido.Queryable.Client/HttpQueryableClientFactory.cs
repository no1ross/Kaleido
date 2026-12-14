namespace Kaleido.Queryable.Client;

internal sealed class HttpQueryableClientFactory(
    IKaleidoRegistryTargetResolver targets,
    IHttpClientFactory httpClientFactory,
    IKaleidoInboundCallerAccessor inboundCaller,
    IKaleidoCorrelationContextAccessor correlation,
    KaleidoServiceOptions localServiceOptions)
    : IKaleidoQueryableClientFactory
{
    public IKaleidoQueryableClient GetClient(string serviceName) => CreateClient(serviceName, serviceVersion: null);

    public IKaleidoQueryableClient GetClient(string serviceName, string serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceVersion);
        return CreateClient(serviceName, serviceVersion);
    }

    private HttpQueryableClient CreateClient(string serviceName, string? serviceVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        return new HttpQueryableClient(serviceName, serviceVersion, targets, httpClientFactory, inboundCaller, correlation, localServiceOptions);
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Http.Client;

internal sealed class KaleidoLocalRegistryWarmup(
    IServiceScopeFactory scopes,
    KaleidoClientOptions options,
    IServiceProviderIsKeyedService keyedServices) : IHostedService
{
    private const int MaxConcurrentReads = 8;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Targets.Any(target => string.Equals(target.Transport, "grpc", StringComparison.OrdinalIgnoreCase))
            && !keyedServices.IsKeyedService(typeof(IKaleidoRegistryTargetResolver), "grpc"))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A direct gRPC target requires the gRPC client adapter.");
        }

        using var gate = new SemaphoreSlim(MaxConcurrentReads);
        await Task.WhenAll(options.Targets
            .Where(target => target.Transport is null or "http")
            .Select(target => WarmAsync(target, gate, cancellationToken)));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task WarmAsync(KaleidoDirectTargetOptions target, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = scopes.CreateScope();
            var resolver = scope.ServiceProvider.GetRequiredKeyedService<IKaleidoRegistryTargetResolver>("http");
            await resolver.ResolveAsync(target.ServiceName, target.ServiceVersion, ["http"], cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }
}

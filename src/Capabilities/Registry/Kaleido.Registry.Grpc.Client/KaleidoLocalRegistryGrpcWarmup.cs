using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Grpc.Client;

internal sealed class KaleidoLocalRegistryGrpcWarmup(
    IServiceScopeFactory scopes,
    KaleidoDirectTargets targets,
    IServiceProviderIsKeyedService keyedServices) : IHostedService
{
    private const int MaxConcurrentReads = 8;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (targets.Targets.Any(target => string.Equals(target.Transport, "http", StringComparison.OrdinalIgnoreCase))
            && !keyedServices.IsKeyedService(typeof(IKaleidoRegistryTargetResolver), "http"))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A direct HTTP target requires the HTTP client adapter.");
        }

        using var gate = new SemaphoreSlim(MaxConcurrentReads);
        await Task.WhenAll(targets.Targets
            .Where(target => target.Transport is null || string.Equals(target.Transport, "grpc", StringComparison.OrdinalIgnoreCase))
            .Select(target => WarmAsync(target, gate, cancellationToken)));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task WarmAsync(KaleidoDirectServiceTarget target, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = scopes.CreateScope();
            var resolver = scope.ServiceProvider.GetRequiredKeyedService<IKaleidoRegistryTargetResolver>("grpc");
            await resolver.ResolveAsync(target.ServiceName, target.ServiceVersion, ["grpc"], cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Client;

internal sealed class KaleidoLocalRegistryWarmup(
    IServiceScopeFactory scopes,
    KaleidoClientOptions options) : IHostedService
{
    private const int MaxConcurrentReads = 8;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(MaxConcurrentReads);
        await Task.WhenAll(options.Targets.Select(target => WarmAsync(target, gate, cancellationToken)));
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
            await resolver.ResolveAsync(target.ServiceName, target.ServiceVersion, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }
}

using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry;

internal sealed class KaleidoLocalRegistryStartup(IRegistryV1DefinitionSource definitions) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = definitions.Service();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

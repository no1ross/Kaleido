using System.Security.Cryptography;
using System.Text.Json;

namespace Kaleido.Registry.Http.Server;

internal sealed class KaleidoLocalRegistrySource(
    KaleidoRegistry local,
    KaleidoServiceOptions service,
    TimeProvider time) : IKaleidoRegistrySource
{
    private readonly Lazy<(KaleidoRegistry Registry, KaleidoRegistryAvailability Availability)> _snapshot =
        new(() => Build(local, service, time));

    public Task<KaleidoRegistry> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_snapshot.Value.Registry);

    public Task<KaleidoRegistryAvailability> GetAvailabilityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_snapshot.Value.Availability);

    public Task RefreshAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static (KaleidoRegistry Registry, KaleidoRegistryAvailability Availability) Build(
        KaleidoRegistry local,
        KaleidoServiceOptions service,
        TimeProvider time)
    {
        var http = local.Processes.Any(process => process.Bindings.Http.Count > 0 || process.Steps?.Any(step => step.Bindings.Http.Count > 0) == true)
            || local.Queryables.Any(query => query.Bindings.Http.Count > 0 || query.Views.Any(view => view.Bindings.Http.Count > 0));
        RegistryTransportRoute[] transports = http
            ? [new RegistryTransportRoute { Transport = "http", GatewayRoute = KaleidoHttpRoutePrefix.Service(service.ServiceName, service.ServiceVersion) }]
            : [];
        RegistryServiceRoute[] routes = http
            ? [new RegistryServiceRoute { ServiceName = service.ServiceName, ServiceVersion = service.ServiceVersion, Transports = transports }]
            : [];
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { local.Processes, local.Queryables, Routes = routes }, KaleidoJsonOptions.Options))).ToLowerInvariant();
        var registry = local with { Routes = routes, Revision = revision, GeneratedAt = time.GetUtcNow() };
        var availability = new KaleidoRegistryAvailability
        {
            Services = [new RegistryServiceAvailability
            {
                ServiceName = service.ServiceName,
                ServiceVersion = service.ServiceVersion,
                Status = RegistryStatusNames.NotReported,
                Transports = transports,
            }],
            CapabilitiesRevision = revision,
            GeneratedAt = registry.GeneratedAt,
            Revision = revision,
        };
        return (registry, availability);
    }
}

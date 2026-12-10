using System.Security.Cryptography;
using System.Text.Json;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry;

internal interface IKaleidoLocalRegistrySnapshot
{
    RegistryDocument Document();
}

internal sealed class KaleidoLocalRegistrySnapshot(
    IRegistryV1DefinitionSource definitions,
    IRegistryV1RouteSource routes,
    TimeProvider time) : IKaleidoLocalRegistrySnapshot
{
    private readonly Lazy<RegistryDocument> _document = new(() => Build(definitions.Service(), routes.Route(), time));

    public RegistryDocument Document() => _document.Value;

    private static RegistryDocument Build(ServiceDefinition service, RouteDefinition route, TimeProvider time)
    {
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Service = service, Route = route }, JsonSerializerOptions.Web))).ToLowerInvariant();
        return new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = time.GetUtcNow(), Revision = revision },
            Services = [service],
            Routing = [route],
            Diagnostics = new RegistryDiagnostics(),
        };
    }
}

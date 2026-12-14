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
    TimeProvider time) : IKaleidoLocalRegistrySnapshot
{
    private readonly Lazy<RegistryDocument> _document = new(() => Build(definitions.Service(), time));

    public RegistryDocument Document() => _document.Value;

    private static RegistryDocument Build(ServiceDefinition service, TimeProvider time)
    {
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(service, JsonSerializerOptions.Web))).ToLowerInvariant();
        return new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = time.GetUtcNow(), Revision = revision },
            Services = [service],
            Diagnostics = new RegistryDiagnostics(),
        };
    }
}

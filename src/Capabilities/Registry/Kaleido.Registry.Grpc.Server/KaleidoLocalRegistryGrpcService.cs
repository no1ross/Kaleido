using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry.Grpc.V1;
using ProtoRegistry = Kaleido.Registry.Grpc.V1.KaleidoLocalRegistry;

namespace Kaleido.Registry.Grpc.Server;

internal sealed class KaleidoLocalRegistryGrpcService(
    IKaleidoLocalRegistrySnapshot snapshot,
    IRegistryV1ProtoMapper mapper) : ProtoRegistry.KaleidoLocalRegistryBase
{
    public override Task<RegistryReadReply> Read(RegistryReadRequest request, ServerCallContext context)
    {
        if (request.ContractVersion is not ("" or RegistryContractNames.Version))
        {
            context.Status = new Status(StatusCode.FailedPrecondition, "This Registry listener does not support the requested contract version.");
            context.ResponseTrailers.Add("kaleido-error-code", RegistryErrorCodes.UnsupportedContractVersion);
            return Task.FromResult(new RegistryReadReply());
        }

        var document = snapshot.Document();
        var revision = document.Snapshot.Revision ?? string.Empty;
        if (document.Snapshot.Revision is not null && string.Equals(request.Revision, revision, StringComparison.Ordinal))
        {
            return Task.FromResult(new RegistryReadReply { Revision = revision, NotModified = true });
        }

        return Task.FromResult(new RegistryReadReply { Revision = revision, Document = mapper.ToWire(document) });
    }
}

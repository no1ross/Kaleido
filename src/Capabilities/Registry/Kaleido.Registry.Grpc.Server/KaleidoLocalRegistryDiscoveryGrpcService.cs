using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Registry.Grpc.V1;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using ProtoDiscovery = Kaleido.Registry.Grpc.V1.KaleidoLocalRegistryDiscovery;

namespace Kaleido.Registry.Grpc.Server;

internal sealed class KaleidoLocalRegistryDiscoveryGrpcService(
    IKaleidoLocalRegistrySnapshot snapshot,
    IRegistryV1ProtoMapper mapper,
    IRegistryCallerAccessEvaluator evaluator,
    IKaleidoGrpcCorrelation grpcCorrelation,
    IKaleidoInboundCallerAccessor inbound,
    IKaleidoCorrelationContextInitializer correlation) : ProtoDiscovery.KaleidoLocalRegistryDiscoveryBase
{
    public override async Task<RegistryReadReply> Discover(RegistryReadRequest request, ServerCallContext context)
    {
        if (request.ContractVersion is not ("" or RegistryContractNames.Version))
        {
            Refuse(context, StatusCode.FailedPrecondition, RegistryErrorCodes.UnsupportedContractVersion);
            return new RegistryReadReply();
        }

        var http = context.GetHttpContext();
        KaleidoCorrelationContext incoming;
        try
        {
            var trust = http.RequestServices.GetService<IAuthenticationSchemeProvider>() is null
                || http.User.Identity?.IsAuthenticated == true;
            incoming = grpcCorrelation.Read(context.RequestHeaders, http.User, http.TraceIdentifier, trust);
        }
        catch (KaleidoValidationException failure)
        {
            Refuse(context, StatusCode.InvalidArgument, failure.Code);
            return new RegistryReadReply();
        }

        inbound.Set(http.User, http.Request.Headers.Authorization.ToString());
        correlation.Initialize(incoming);
        context.ResponseTrailers.Add(KaleidoGrpcMetadataNames.RequestId, incoming.RequestId);
        var document = await IRegistryCallerAccessEvaluator.CreateView().ForCallerAsync(snapshot.Document(), http.User,
            evaluator, local: true, context.CancellationToken);
        var revision = document.Snapshot.Revision ?? string.Empty;
        return document.Snapshot.Revision is not null && string.Equals(request.Revision, revision, StringComparison.Ordinal)
            ? new RegistryReadReply { Revision = revision, NotModified = true }
            : new RegistryReadReply { Revision = revision, Document = mapper.ToWire(document) };
    }

    private static void Refuse(ServerCallContext context, StatusCode status, string code)
    {
        context.Status = new Status(status, "The Registry gRPC discovery request could not be completed.");
        context.ResponseTrailers.Add("kaleido-error-code", code);
    }
}

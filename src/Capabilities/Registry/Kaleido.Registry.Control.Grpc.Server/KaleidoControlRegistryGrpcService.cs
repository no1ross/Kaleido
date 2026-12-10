using System.Security.Claims;
using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Registry.Grpc;
using Kaleido.Registry.Grpc.V1;
using Kaleido.Registry.Server;
using Kaleido.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ProtoRegistry = Kaleido.Registry.Grpc.V1.KaleidoControlRegistry;

namespace Kaleido.Registry.Control.Grpc.Server;

internal sealed class KaleidoControlRegistryGrpcService(
    IControlRegistry control,
    IKaleidoRegistrySource registry,
    IRegistryStatusReader status,
    IRegistryV1ProtoMapper mapper,
    KaleidoRegistryOptions options,
    KaleidoServerOptions serverOptions,
    IAuthorizationService authorization,
    IRegistryCallerAccessEvaluator evaluator,
    IKaleidoGrpcCorrelation grpcCorrelation,
    IKaleidoInboundCallerAccessor inbound,
    IKaleidoCorrelationContextInitializer correlation) : ProtoRegistry.KaleidoControlRegistryBase
{
    public override async Task<RegistryLeaseV1> Register(RegistryRegistrationV1 request, ServerCallContext context)
    {
        if (!await AllowedAsync(context, options.RegistrantPolicy))
        {
            Deny(context, RegistryErrorCodes.RegistrantNotAllowed);
            return new RegistryLeaseV1();
        }

        try
        {
            return Lease(await control.RegisterAsync(mapper.FromWire(request), Registrant(context), context.CancellationToken), context);
        }
        catch (Exception failure) when (failure is FormatException or KaleidoFrameworkException)
        {
            Invalid(context);
            return new RegistryLeaseV1();
        }
    }

    public override async Task<RegistryLeaseV1> Heartbeat(RegistryHeartbeatRequestV1 request, ServerCallContext context)
    {
        if (!await AllowedAsync(context, options.RegistrantPolicy))
        {
            Deny(context, RegistryErrorCodes.RegistrantNotAllowed);
            return new RegistryLeaseV1();
        }

        try
        {
            var (instanceId, heartbeat) = mapper.FromWire(request);
            return Lease(await control.HeartbeatAsync(instanceId, heartbeat, Registrant(context), context.CancellationToken), context);
        }
        catch (Exception failure) when (failure is FormatException or KaleidoFrameworkException)
        {
            Invalid(context);
            return new RegistryLeaseV1();
        }
    }

    public override async Task<RegistryDeregisterReplyV1> Deregister(RegistryDeregisterRequestV1 request, ServerCallContext context)
    {
        if (!await AllowedAsync(context, options.RegistrantPolicy))
        {
            Deny(context, RegistryErrorCodes.RegistrantNotAllowed);
            return new RegistryDeregisterReplyV1();
        }

        try
        {
            var (contract, instanceId) = mapper.FromWire(request);
            if (!ValidContract(contract))
            {
                Invalid(context);
                return new RegistryDeregisterReplyV1();
            }

            var answer = await control.DeregisterAsync(instanceId, Registrant(context), context.CancellationToken);
            if (answer.Kind is not RegistryAnswerKind.Removed)
            {
                Failure(context, answer);
            }
        }
        catch (Exception failure) when (failure is FormatException or KaleidoFrameworkException)
        {
            Invalid(context);
        }

        return new RegistryDeregisterReplyV1();
    }

    public override async Task<RegistryReadReply> GetRegistry(RegistryReadRequest request, ServerCallContext context)
    {
        if (!ValidRead(request, context))
        {
            return new RegistryReadReply();
        }

        var document = await registry.GetAsync(context.CancellationToken);
        if (await AllowedAsync(context, options.ReaderPolicy))
        {
            return Read(document, request);
        }

        var principal = context.GetHttpContext().User;
        if (!StampInbound(context))
        {
            return new RegistryReadReply();
        }

        var hydrated = document with
        {
            Snapshot = document.Snapshot with
            {
                Partial = document.Diagnostics.Errors.Count > 0 || document.Diagnostics.MissingServices.Count > 0,
            },
        };
        var filtered = await IRegistryCallerAccessEvaluator.CreateView().ForCallerAsync(hydrated, principal,
            evaluator, local: false, context.CancellationToken);
        return Read(filtered, request);
    }

    public override async Task<RegistryReadReply> GetCapabilities(RegistryReadRequest request, ServerCallContext context)
    {
        if (!await ReaderAsync(context) || !ValidRead(request, context))
        {
            return new RegistryReadReply();
        }

        var document = await status.GetCapabilitiesAsync(context.CancellationToken);
        return Read(document, request);
    }

    public override async Task<RegistryAvailabilityReadReplyV1> GetAvailability(RegistryReadRequest request, ServerCallContext context)
    {
        if (!await ReaderAsync(context) || !ValidRead(request, context))
        {
            return new RegistryAvailabilityReadReplyV1();
        }

        var document = await registry.GetAvailabilityAsync(context.CancellationToken);
        var revision = document.Snapshot.Revision ?? string.Empty;
        return Unchanged(document.Snapshot.Revision, request)
            ? new RegistryAvailabilityReadReplyV1 { NotModified = true, Revision = revision }
            : new RegistryAvailabilityReadReplyV1 { Document = mapper.ToWire(document), Revision = revision };
    }

    public override async Task<RegistryStatusReadReplyV1> GetStatus(RegistryReadRequest request, ServerCallContext context)
    {
        if (!await ReaderAsync(context) || !ValidRead(request, context))
        {
            return new RegistryStatusReadReplyV1();
        }

        var document = await status.GetStatusAsync(context.CancellationToken);
        var revision = document.Snapshot.Revision ?? string.Empty;
        return Unchanged(document.Snapshot.Revision, request)
            ? new RegistryStatusReadReplyV1 { NotModified = true, Revision = revision }
            : new RegistryStatusReadReplyV1 { Document = mapper.ToWire(document), Revision = revision };
    }

    private RegistryReadReply Read(RegistryDocument document, RegistryReadRequest request)
    {
        var revision = document.Snapshot.Revision ?? string.Empty;
        return Unchanged(document.Snapshot.Revision, request)
            ? new RegistryReadReply { NotModified = true, Revision = revision }
            : new RegistryReadReply { Document = mapper.ToWire(document), Revision = revision };
    }

    private static bool Unchanged(string? revision, RegistryReadRequest request) =>
        revision is not null && string.Equals(request.Revision, revision, StringComparison.Ordinal);

    private bool StampInbound(ServerCallContext context)
    {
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
            context.Status = new Status(StatusCode.InvalidArgument, "The Registry gRPC correlation metadata is invalid.");
            context.ResponseTrailers.Add("kaleido-error-code", failure.Code);
            return false;
        }

        inbound.Set(http.User, http.Request.Headers.Authorization.ToString());
        correlation.Initialize(incoming);
        context.ResponseTrailers.Add(KaleidoGrpcMetadataNames.RequestId, incoming.RequestId);
        return true;
    }

    private async Task<bool> ReaderAsync(ServerCallContext context)
    {
        if (await AllowedAsync(context, options.ReaderPolicy))
        {
            return true;
        }

        Deny(context, RegistryErrorCodes.ReaderNotAllowed);
        return false;
    }

    private async Task<bool> AllowedAsync(ServerCallContext context, string? policy) =>
        serverOptions.AuthorizationMode == KaleidoAuthorizationMode.None
        || (policy is not null && (await authorization.AuthorizeAsync(context.GetHttpContext().User, policy)).Succeeded);

    private static RegistryCaller Registrant(ServerCallContext context)
    {
        var principal = context.GetHttpContext().User;
        return new RegistryCaller(
            principal.FindFirst("azp")?.Value ?? principal.FindFirst("appid")?.Value
                ?? principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            [.. principal.Identities.Where(identity => identity.IsAuthenticated)
                .SelectMany(identity => identity.FindAll(identity.RoleClaimType))
                .Select(claim => claim.Value).Distinct(StringComparer.Ordinal)]);
    }

    private RegistryLeaseV1 Lease(RegistryAnswer answer, ServerCallContext context)
    {
        if (answer.Kind is RegistryAnswerKind.Leased && answer.Lease is { } lease)
        {
            return mapper.ToWire(lease);
        }

        Failure(context, answer);
        return new RegistryLeaseV1();
    }

    private static void Failure(ServerCallContext context, RegistryAnswer answer)
    {
        context.Status = new Status(answer.Kind switch
        {
            RegistryAnswerKind.NotAllowed => StatusCode.PermissionDenied,
            RegistryAnswerKind.Unknown => StatusCode.NotFound,
            RegistryAnswerKind.Invalid => StatusCode.InvalidArgument,
            _ => StatusCode.Internal,
        }, answer.Message ?? "Registry control request failed.");
        context.ResponseTrailers.Add("kaleido-error-code", answer.Code ?? RegistryErrorCodes.InvalidRegistration);
    }

    private static bool ValidRead(RegistryReadRequest request, ServerCallContext context)
    {
        if (request.ContractVersion is "" or RegistryContractNames.Version)
        {
            return true;
        }

        context.Status = new Status(StatusCode.FailedPrecondition, "This Registry listener does not support the requested contract version.");
        context.ResponseTrailers.Add("kaleido-error-code", RegistryErrorCodes.UnsupportedContractVersion);
        return false;
    }

    private static bool ValidContract(RegistryContractDescriptor contract) =>
        string.Equals(contract.Name, RegistryContractNames.Registry, StringComparison.Ordinal)
        && string.Equals(contract.Version, RegistryContractNames.Version, StringComparison.Ordinal);

    private static void Invalid(ServerCallContext context)
    {
        context.Status = new Status(StatusCode.InvalidArgument, "The Registry control request has invalid V1 fields.");
        context.ResponseTrailers.Add("kaleido-error-code", RegistryErrorCodes.InvalidRegistration);
    }

    private static void Deny(ServerCallContext context, string code)
    {
        context.Status = new Status(StatusCode.PermissionDenied, "The caller is not allowed to access this Registry operation.");
        context.ResponseTrailers.Add("kaleido-error-code", code);
    }
}

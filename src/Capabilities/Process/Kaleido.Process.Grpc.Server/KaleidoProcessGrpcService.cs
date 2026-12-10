using System.Security.Claims;
using Grpc.Core;
using Kaleido.Grpc;
using Kaleido.Observability;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Kaleido.Process.Grpc.V1;
using Kaleido.Process.Storage;
using ProtoProcess = Kaleido.Process.Grpc.V1.KaleidoProcess;

namespace Kaleido.Process.Grpc.Server;

internal sealed class KaleidoProcessGrpcService(
    IProcessorRuntime runtime,
    IProcessContextStore store,
    IProcessV1ProtoMapper mapper,
    IProcessGrpcInputMapper input,
    IProcessGrpcAccess access,
    IProcessGrpcIdempotency idempotency,
    KaleidoServiceOptions service,
    IKaleidoInboundCallerAccessor inbound,
    IKaleidoCorrelationContextInitializer correlation,
    IKaleidoGrpcCorrelation grpcCorrelation) : ProtoProcess.KaleidoProcessBase
{
    public override async Task<ProcessExecuteReplyV1> Execute(ProcessExecuteRequestV1 request, ServerCallContext context)
    {
        if (!TryStampInbound(context, request.HasProcessId && Guid.TryParse(request.ProcessId, out var parsed) ? parsed : null))
        {
            return new ProcessExecuteReplyV1();
        }

        var caller = context.GetHttpContext().User;
        try
        {
            await access.AuthorizeStepsAsync(request.Steps.Select(step => step.StepName), caller, context.CancellationToken);
        }
        catch (KaleidoAuthorizationException failure)
        {
            Fail(context, failure.CallerIsAuthenticated ? StatusCode.PermissionDenied : StatusCode.Unauthenticated,
                ProcessorErrorCodes.NotPermitted);
            return new ProcessExecuteReplyV1();
        }

        ProcessRequest typed;
        try
        {
            typed = input.FromWire(request);
        }
        catch (KaleidoValidationException failure)
        {
            Fail(context, StatusCode.InvalidArgument, failure.Code);
            return new ProcessExecuteReplyV1();
        }

        return await idempotency.ExecuteAsync(request, context,
            cancellationToken => ExecuteAdmittedAsync(typed, caller, cancellationToken), context.CancellationToken);
    }

    private async Task<ProcessExecuteReplyV1> ExecuteAdmittedAsync(ProcessRequest request, ClaimsPrincipal caller,
        CancellationToken cancellationToken)
    {
        var result = await runtime.ExecuteAsync(request, cancellationToken);
        return new ProcessExecuteReplyV1 { Result = mapper.ToWire(await access.ForCallerAsync(result, caller, cancellationToken)) };
    }

    public override async Task<ProcessStateReplyV1> GetState(ProcessStateRequestV1 request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.ProcessId, out var processId))
        {
            Fail(context, StatusCode.InvalidArgument, ProcessorErrorCodes.InvalidRequest);
            return new ProcessStateReplyV1();
        }

        if (!TryStampInbound(context, processId))
        {
            return new ProcessStateReplyV1();
        }

        var caller = context.GetHttpContext().User;
        try
        {
            await access.AuthorizeStateAsync(caller, context.CancellationToken);
        }
        catch (KaleidoAuthorizationException failure)
        {
            Fail(context, failure.CallerIsAuthenticated ? StatusCode.PermissionDenied : StatusCode.Unauthenticated,
                ProcessorErrorCodes.NotPermitted);
            return new ProcessStateReplyV1();
        }

        var stored = await store.LoadAsync(new ProcessKey(service.ServiceName, service.ServiceVersion, processId), context.CancellationToken);
        if (stored is null)
        {
            Fail(context, StatusCode.NotFound, ProcessorErrorCodes.ProcessNotFound);
            return new ProcessStateReplyV1();
        }

        var snapshot = ProcessStateSnapshot.FromContext(stored);
        return new ProcessStateReplyV1 { Snapshot = mapper.ToWire(await access.ForCallerAsync(snapshot, caller, context.CancellationToken)) };
    }

    private bool TryStampInbound(ServerCallContext context, Guid? processId)
    {
        var http = context.GetHttpContext();
        KaleidoCorrelationContext incoming;
        try
        {
            var trust = http.RequestServices.GetService<IAuthenticationSchemeProvider>() is null
                || http.User.Identity?.IsAuthenticated == true;
            incoming = grpcCorrelation.Read(context.RequestHeaders, http.User, http.TraceIdentifier, trust, processId);
        }
        catch (KaleidoValidationException failure)
        {
            Fail(context, StatusCode.InvalidArgument, failure.Code);
            return false;
        }

        inbound.Set(http.User, http.Request.Headers.Authorization.ToString());
        correlation.Initialize(incoming);
        context.ResponseTrailers.Add(KaleidoGrpcMetadataNames.RequestId, incoming.RequestId);
        if (incoming.ProcessId is { } id)
        {
            context.ResponseTrailers.Add(KaleidoGrpcMetadataNames.ProcessId, id.ToString("D"));
        }

        return true;
    }

    private static void Fail(ServerCallContext context, StatusCode status, string code)
    {
        context.Status = new Status(status, "The Process gRPC operation could not be completed.");
        context.ResponseTrailers.Add("kaleido-error-code", code);
    }
}

using System.Security.Claims;
using Grpc.Core;
using Kaleido.Observability;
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
    IKaleidoCorrelationContextInitializer correlation) : ProtoProcess.KaleidoProcessBase
{
    public override async Task<ProcessExecuteReplyV1> Execute(ProcessExecuteRequestV1 request, ServerCallContext context)
    {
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

        StampInbound(context, typed.ProcessId);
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

        StampInbound(context, processId);
        var stored = await store.LoadAsync(new ProcessKey(service.ServiceName, service.ServiceVersion, processId), context.CancellationToken);
        if (stored is null)
        {
            Fail(context, StatusCode.NotFound, ProcessorErrorCodes.ProcessNotFound);
            return new ProcessStateReplyV1();
        }

        var snapshot = ProcessStateSnapshot.FromContext(stored);
        return new ProcessStateReplyV1 { Snapshot = mapper.ToWire(await access.ForCallerAsync(snapshot, caller, context.CancellationToken)) };
    }

    private void StampInbound(ServerCallContext context, Guid? processId)
    {
        var http = context.GetHttpContext();
        var principal = http.User;
        inbound.Set(principal, http.Request.Headers.Authorization.ToString());
        correlation.Initialize(new KaleidoCorrelationContext
        {
            RequestId = http.TraceIdentifier,
            ProcessId = processId,
            CallerId = principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            CallerActor = principal.FindFirst("azp")?.Value ?? principal.FindFirst("appid")?.Value,
            CallerName = principal.Identity?.Name,
        });
    }

    private static void Fail(ServerCallContext context, StatusCode status, string code)
    {
        context.Status = new Status(status, "The Process gRPC operation could not be completed.");
        context.ResponseTrailers.Add("kaleido-error-code", code);
    }
}

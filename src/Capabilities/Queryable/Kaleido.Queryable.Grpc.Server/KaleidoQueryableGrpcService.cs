using System.Reflection;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Observability;
using Kaleido.Queryable.Grpc.V1;
using Kaleido.Queryable.Metadata;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Queryable.Grpc.Server;

internal sealed class KaleidoQueryableGrpcService(
    IQueryableService queryable,
    IQuerySourceRegistry sources,
    IQueryViewRegistry views,
    IQueryableV1Definitions definitions,
    IQueryableGrpcRequestMapper mapper,
    KaleidoServerOptions options,
    KaleidoServiceOptions localService,
    IAuthorizationService authorization,
    IKaleidoInboundCallerAccessor inboundCaller,
    IKaleidoCorrelationContextInitializer correlationInitializer,
    IKaleidoGrpcCorrelation grpcCorrelation) : ProtoQueryable.KaleidoQueryableBase
{
    private const int MaxDynamicValueBytes = 65_536;
    private static readonly MethodInfo Invoke = typeof(KaleidoQueryableGrpcService)
        .GetMethod(nameof(InvokeTypedAsync), BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.ReflectionError, "Queryable gRPC dispatch method was not found.");

    public override async Task<QueryReplyV1> Query(QueryRequestV1 request, ServerCallContext context)
    {
        try
        {
            return await QueryCoreAsync(request, context);
        }
        catch (KaleidoValidationException failure)
        {
            return Refuse(context, StatusCode.InvalidArgument, failure.Code);
        }
    }

    private async Task<QueryReplyV1> QueryCoreAsync(QueryRequestV1 request, ServerCallContext context)
    {
        StampInbound(context);
        var source = sources.Registrations.FirstOrDefault(registration =>
            string.Equals(definitions.Source(registration.SourceType).Id, request.Source, StringComparison.Ordinal));
        if (source is null)
        {
            return Refuse(context, StatusCode.NotFound, QueryableErrorCodes.SourceNotFound);
        }

        QueryViewRegistration? view = null;
        var access = definitions.Source(source.SourceType).Access;
        if (request.View.Length > 0)
        {
            view = views.Registrations.FirstOrDefault(candidate => candidate.SourceType == source.SourceType
                && string.Equals(definitions.View(candidate.QueryViewType).Id, request.View, StringComparison.Ordinal));
            if (view is null)
            {
                return Refuse(context, StatusCode.NotFound, QueryableErrorCodes.ViewNotFound);
            }

            access = definitions.View(view.QueryViewType).Access;
        }

        if (!await AllowedAsync(access, context))
        {
            return Refuse(context, StatusCode.PermissionDenied, QueryableErrorCodes.AccessDenied);
        }

        var query = mapper.Resolve(request, definitions.Source(source.SourceType).Fields, source.QueryContextType, definitions);
        var parameterType = view?.ViewParametersType ?? source.ParametersType;
        var parameters = mapper.Parameters(request.ParametersJson, parameterType);
        var task = (Task<QueryReplyV1>?)Invoke.MakeGenericMethod(view?.QueryViewType ?? source.SourceType,
            view?.ViewType ?? source.ResultType, parameterType).Invoke(this,
            [parameters, query, context.CancellationToken]);
        return await (task ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.ReflectionError,
            "Queryable gRPC dispatch returned no task."));
    }

    private async Task<QueryReplyV1> InvokeTypedAsync<TQuery, TResult, TParameters>(
        object? parameters, QueryBody? body, CancellationToken cancellationToken)
        where TQuery : class where TResult : class where TParameters : class
    {
        var result = await queryable.QueryAsync<TQuery, TResult>(new QueryRequest<TParameters>(parameters as TParameters, body), cancellationToken);
        var answer = new QueryReplyV1
        {
            TotalCount = result.TotalCount,
            Offset = result.Offset,
            PageSize = result.PageSize,
        };
        answer.Rows.Add(result.Results.Select(Row));
        return answer;
    }

    private static QueryRowV1 Row<T>(T value) where T : class
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
        if (bytes.Length > MaxDynamicValueBytes)
        {
            throw new KaleidoFrameworkException(FrameworkErrorCodes.InvalidHandlerResult,
                "A Queryable gRPC row exceeds the bounded dynamic-value limit.");
        }

        return new QueryRowV1 { ValueJson = ByteString.CopyFrom(bytes) };
    }

    private async Task<bool> AllowedAsync(AccessDefinition? access, ServerCallContext context)
    {
        if (options.AuthorizationMode == KaleidoAuthorizationMode.None)
        {
            return true;
        }

        if (access is { Mode: "anonymous", Requirements.Count: 0 })
        {
            return true;
        }

        if (options.AuthorizationMode == KaleidoAuthorizationMode.ZeroTrust
            && access is null or { Mode: "unspecified" })
        {
            return false;
        }

        var principal = context.GetHttpContext().User;
        if (principal.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (access is not { Mode: "restricted" })
        {
            return true;
        }

        foreach (var requirement in access.Requirements)
        {
            if (requirement is { Type: "role", Namespace: null, Match: "any" }
                && requirement.Values.Any(principal.IsInRole))
            {
                continue;
            }

            if (requirement is { Type: "policy-reference", Match: "all" }
                && string.Equals(requirement.Namespace, localService.ServiceName, StringComparison.Ordinal)
                && requirement.Values.Count == 1
                && (await authorization.AuthorizeAsync(principal, requirement.Values[0])).Succeeded)
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private void StampInbound(ServerCallContext context)
    {
        var http = context.GetHttpContext();
        var trust = http.RequestServices.GetService<IAuthenticationSchemeProvider>() is null
            || http.User.Identity?.IsAuthenticated == true;
        var incoming = grpcCorrelation.Read(context.RequestHeaders, http.User, http.TraceIdentifier, trust);
        inboundCaller.Set(http.User, http.Request.Headers.Authorization.ToString());
        correlationInitializer.Initialize(incoming);
        context.ResponseTrailers.Add(KaleidoGrpcMetadataNames.RequestId, incoming.RequestId);
        if (incoming.ProcessId is { } id)
        {
            context.ResponseTrailers.Add(KaleidoGrpcMetadataNames.ProcessId, id.ToString("D"));
        }
    }

    private static QueryReplyV1 Refuse(ServerCallContext context, StatusCode status, string code)
    {
        context.Status = new Status(status, "The Queryable operation is not available to this caller.");
        context.ResponseTrailers.Add("kaleido-error-code", code);
        return new QueryReplyV1();
    }
}

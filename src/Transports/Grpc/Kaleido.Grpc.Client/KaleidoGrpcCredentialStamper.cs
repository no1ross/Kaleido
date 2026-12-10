using Grpc.Core;
using Kaleido.Exceptions;
using Kaleido.Observability;

namespace Kaleido.Grpc.Client;

internal interface IKaleidoGrpcCredentialStamper
{
    ValueTask<Metadata> ServiceAsync(CancellationToken cancellationToken);

    ValueTask<Metadata> ForCallerAsync(CancellationToken cancellationToken);
}

internal sealed class KaleidoGrpcCredentialStamper(
    IKaleidoGrpcCredentials credentials,
    IKaleidoInboundCallerAccessor inbound) : IKaleidoGrpcCredentialStamper
{
    public async ValueTask<Metadata> ServiceAsync(CancellationToken cancellationToken) =>
        Header(await credentials.ServiceAuthorizationAsync(cancellationToken));

    public async ValueTask<Metadata> ForCallerAsync(CancellationToken cancellationToken)
    {
        if (!inbound.IsInboundRequest)
        {
            return await ServiceAsync(cancellationToken);
        }

        if (inbound.Principal is not { } caller)
        {
            return [];
        }

        var authorization = await credentials.CallerAuthorizationAsync(caller, inbound.Credential, cancellationToken);
        if (string.IsNullOrWhiteSpace(authorization))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "An authenticated caller's gRPC request requires the host's caller-scoped credential; the service's own credential cannot replace it.");
        }

        return Header(authorization);
    }

    private static Metadata Header(string? authorization)
    {
        var headers = new Metadata();
        if (!string.IsNullOrWhiteSpace(authorization))
        {
            if (authorization.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "A gRPC authorization value must not contain line breaks.");
            }

            headers.Add("authorization", authorization);
        }

        return headers;
    }
}

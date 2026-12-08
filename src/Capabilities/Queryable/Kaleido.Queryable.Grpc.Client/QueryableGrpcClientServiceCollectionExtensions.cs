using Grpc.Net.Client;
using Kaleido.DirectTargets;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Queryable.Grpc.Client;

/// <summary>Registers explicitly selected Queryable gRPC clients without HTTP fallback or implicit Registry participation.</summary>
public static class QueryableGrpcClientServiceCollectionExtensions
{
    internal const string ChannelPoolKey = "kaleido-queryable";

    /// <summary>Installs gRPC-only source/view clients against an already configured Registry resolver.</summary>
    /// <param name="builder">The service client builder.</param>
    /// <param name="createChannel">Creates an SDK-owned channel for the exact approved direct origin or central gateway provided to it; do not attach a default Authorization header.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddQueryableGrpcClients(this IKaleidoBuilder builder, Func<Uri, GrpcChannel> createChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createChannel);
        if (!builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver))
            || !builder.Services.Any(service => service.ServiceType == typeof(RegistryGrpcClientTransportMarker)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Register the gRPC Registry resolver before adding Queryable gRPC clients.");
        }

        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoQueryableClientFactory)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Only one explicit Queryable client transport may be registered.");
        }

        Uri? gateway = null;
        if (builder.Configuration["Kaleido:BaseUrl"] is { } configured)
        {
            if (!Uri.TryCreate(configured, UriKind.Absolute, out gateway)
                || gateway.Scheme is not ("http" or "https") || gateway.UserInfo.Length > 0
                || !string.Equals(gateway.AbsolutePath, "/", StringComparison.Ordinal)
                || gateway.Query.Length > 0 || gateway.Fragment.Length > 0
                || builder.Services.Any(service => service.ServiceType == typeof(KaleidoDirectTargets)))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "Kaleido:BaseUrl must be a trusted central origin, not a direct target or path.");
            }
        }

        builder.AddGrpcClientCredentials().AddGrpcClientResilience().AddGrpcCorrelation()
            .AddGrpcChannelPool(ChannelPoolKey, createChannel);
        builder.Services.TryAddSingleton(new QueryableGrpcChannelFactory(gateway));
        builder.Services.TryAddScoped<IQueryableGrpcWireMapper, QueryableGrpcWireMapper>();
        builder.Services.TryAddScoped<IKaleidoQueryableClientFactory, KaleidoGrpcQueryableClientFactory>();
        return builder;
    }
}

internal sealed record QueryableGrpcChannelFactory(Uri? Gateway);

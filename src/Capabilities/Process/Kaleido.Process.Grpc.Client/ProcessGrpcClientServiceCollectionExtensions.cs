using Grpc.Net.Client;
using Kaleido.DirectTargets;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Registry.Grpc.Client;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Process.Grpc.Client;

/// <summary>Registers explicit outbound Process gRPC calls without HTTP fallback or hidden Registry participation.</summary>
public static class ProcessGrpcClientServiceCollectionExtensions
{
    internal const string ChannelPoolKey = "kaleido-process";

    /// <summary>Installs a Process gRPC client factory against the already configured gRPC Registry resolver.</summary>
    /// <param name="builder">The service client builder.</param>
    /// <param name="createChannel">Creates an SDK-owned channel for an approved direct origin or central gateway, without built-in Authorization.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddProcessGrpcClients(this IKaleidoBuilder builder, Func<Uri, GrpcChannel> createChannel)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(createChannel);
        if (!builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver))
            || !builder.Services.Any(service => service.ServiceType == typeof(RegistryGrpcClientTransportMarker)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Register the explicit gRPC Registry resolver before Process gRPC clients.");
        }

        if (builder.Services.Any(service => service.ServiceType == typeof(IKaleidoProcessorClientFactory)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Only one explicit Process client transport may be registered.");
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
                    "The Process gRPC gateway must be an approved origin, never a direct target or path.");
            }
        }

        builder.AddGrpcClientCredentials().AddGrpcClientResilience().AddGrpcCorrelation().AddProcessGrpcWire()
            .AddGrpcChannelPool(ChannelPoolKey, createChannel);
        builder.Services.TryAddSingleton(new ProcessGrpcChannelFactory(gateway));
        builder.Services.TryAddScoped<IKaleidoProcessorClientFactory, KaleidoGrpcProcessorClientFactory>();
        return builder;
    }
}

internal sealed record ProcessGrpcChannelFactory(Uri? Gateway);

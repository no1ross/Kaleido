using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Process.Http.Client;

/// <summary>Registers Process HTTP clients over a separately hydrated Registry participant.</summary>
public static class ProcessHttpClientServiceCollectionExtensions
{
    /// <summary>Installs the named gateway client and scoped Process factory without starting Registry participation.</summary>
    /// <param name="builder">The Kaleido host builder.</param>
    /// <param name="options">Shared gateway settings from code, overridden by configuration.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IKaleidoBuilder AddProcessHttpClient(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var existing = builder.Services.Where(service => service.ServiceType == typeof(IKaleidoProcessorClientFactory)
            && service.ServiceKey is null).Take(2).ToArray();
        if (existing.Length > 0)
        {
            if (existing.Length == 1 && existing[0].ImplementationType == typeof(KaleidoProcessorClientFactory))
            {
                return builder;
            }

            if (existing.Length != 1 || !builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistryTargetResolver)
                && Equals(service.ServiceKey, "grpc")))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                    "Only the installed gRPC direct client can share a Process factory with HTTP.");
            }
        }

        builder.AddKaleidoHttpClientPipeline(options);
        var named = builder.AddKaleidoNamedClient(KaleidoProcessorClient.ClientName);
        var configured = builder.Services.Last(x => x.ServiceType == typeof(KaleidoClientOptions)).ImplementationInstance as KaleidoClientOptions;
        if (configured?.Resilience is { Enabled: true, MaxRetryAttempts: > 0 } resilience)
        {
            named.AddResilienceHandler("kaleido-process-keyed", (pipeline, context) =>
            {
                pipeline.TimeProvider = context.ServiceProvider.GetRequiredService<TimeProvider>();
                pipeline.AddKeyedPostRetry(resilience);
            });
        }

        builder.Services.TryAddKeyedScoped<IKaleidoProcessorClientFactory, KaleidoProcessorClientFactory>("http");
        builder.Services.TryAddScoped<IKaleidoProcessorClientFactory, KaleidoProcessorClientFactory>();
        builder.Services.AddKeyedScoped<IKaleidoProcessorClient>(KeyedService.AnyKey,
            (provider, key) => provider.GetRequiredService<IKaleidoProcessorClientFactory>()
                .GetClient(key.RequireServiceName()));
        return builder;
    }
}

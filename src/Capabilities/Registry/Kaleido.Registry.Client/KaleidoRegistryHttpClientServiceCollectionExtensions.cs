using Kaleido.Transport.Client.Targets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Client;

/// <summary>Fixed-endpoint Registry HTTP client registration using the shared gateway credential pipeline.</summary>
public static class KaleidoRegistryHttpClientServiceCollectionExtensions
{
    /// <summary>Registers Registry HTTP calls; does not start participation until <c>AddRegistryClient()</c> is called.</summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="options">Gateway client settings from code; configuration overrides them.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryHttpClient(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var existing = builder.Services.Where(service => service.ServiceType == typeof(IKaleidoRegistryClient)).Take(2).ToArray();
        if (existing.Length > 0)
        {
            if (existing.Length == 1 && existing[0].ImplementationType == typeof(KaleidoHttpRegistryClient))
            {
                return builder;
            }

            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Only one explicit central Registry client transport may be registered.");
        }

        builder.AddKaleidoHttpClientPipeline(options);
        builder.AddKaleidoNamedClient(KaleidoHttpRegistryClient.ClientName);
        builder.Services.TryAddScoped<IKaleidoRegistryClient, KaleidoHttpRegistryClient>();
        return builder;
    }

    /// <summary>Installs version-pinned local discovery without registering with the central Registry.</summary>
    /// <param name="builder">The configured Kaleido builder.</param>
    /// <param name="options">Shared gateway settings; configuration overrides supplied values.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddLocalRegistryHttpClient(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddRegistryHttpClient(options);
        if (!builder.Services.Any(x => x.ServiceType == typeof(ICentralRegistrySource)))
        {
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.TryAddSingleton<KaleidoLocalRegistryCacheState>();
            var settings = builder.Services.Last(x => x.ServiceType == typeof(KaleidoClientOptions)).ImplementationInstance as KaleidoClientOptions
                ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions, "Direct HTTP client settings are missing.");
            var configured = settings.Targets.Select(target => new KaleidoDirectServiceTarget
            {
                ServiceName = target.ServiceName,
                ServiceVersion = target.ServiceVersion,
                BaseUrl = target.BaseUrl,
            }).ToArray();
            builder.Services.TryAddSingleton(new KaleidoDirectTargets(configured));
            builder.Services.TryAddKeyedScoped<IKaleidoRegistryTargetResolver, KaleidoLocalRegistryTargetResolver>("http");
            builder.Services.TryAddScoped<IKaleidoRegistryTargetResolver, KaleidoLocalRegistryTargetResolver>();

            if (settings.Targets.Count > 0)
            {
                builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KaleidoLocalRegistryWarmup>());
                builder.Services.AddDependencyHealthCheck();
            }
        }

        return builder;
    }

    /// <summary>Explicitly opts into central Registry hydration and, when this host has callable capabilities, publication and heartbeat over a configured BaseUrl.</summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="options">Gateway client settings from code; configuration overrides them.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryHttpParticipation(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddRegistryHttpClient(options);
        var settings = builder.Services.Last(x => x.ServiceType == typeof(KaleidoClientOptions)).ImplementationInstance as KaleidoClientOptions;
        if (settings?.BaseUrl is null)
        {
            throw new KaleidoConfigurationException(HttpClientErrorCodes.MissingBaseUrl,
                "Configure Kaleido:Client:BaseUrl for central Registry participation.");
        }

        return builder.AddRegistryClient();
    }
}

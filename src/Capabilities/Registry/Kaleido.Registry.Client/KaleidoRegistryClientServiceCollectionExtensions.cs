using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry.Client;

/// <summary>Opt-in transport-neutral Registry participation for a service host.</summary>
public static class KaleidoRegistryClientServiceCollectionExtensions
{
    /// <summary>Registers local publication, lease renewal and a hydrated Registry source; a transport registers <see cref="IKaleidoRegistryClient"/> separately.</summary>
    /// <param name="builder">The host builder with its service identity and capability registrations.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryClient(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (services.Any(x => x.ServiceType == typeof(IKaleidoRegistrySource))
            && !services.Any(x => x.ServiceType == typeof(ICentralRegistrySource)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "A central Registry authority cannot also participate as a Registry client.");
        }

        builder.AddLocalRegistry();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CentralRegistrySource>();
        services.TryAddSingleton<ICentralRegistrySource>(provider => provider.GetRequiredService<CentralRegistrySource>());
        services.Replace(ServiceDescriptor.Singleton<IKaleidoRegistrySource>(provider => provider.GetRequiredService<CentralRegistrySource>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CentralRegistrySync>());
        services.Replace(ServiceDescriptor.Scoped<IKaleidoRegistryTargetResolver, KaleidoRegistryTargetResolver>());
        services.TryAddSingleton<ControlRegistryRegistrar>();
        services.TryAddSingleton<IControlRegistryRegistrar>(provider => provider.GetRequiredService<ControlRegistryRegistrar>());

        if (!services.Any(x => x.ServiceType == typeof(RegistrationHealthCheck)))
        {
            services.AddHostedService(provider => provider.GetRequiredService<ControlRegistryRegistrar>());
            services.AddSingleton<RegistrationHealthCheck>();
            services.AddHealthChecks().Add(new HealthCheckRegistration(
                RegistrationHealthCheck.Name,
                provider => provider.GetRequiredService<RegistrationHealthCheck>(),
                failureStatus: HealthStatus.Unhealthy,
                tags: ["kaleido", "registry", "ready"],
                timeout: TimeSpan.FromSeconds(2)));
        }

        services.AddDependencyHealthCheck();

        return builder;
    }

    internal static IServiceCollection AddDependencyHealthCheck(this IServiceCollection services)
    {
        if (!services.Any(x => x.ServiceType == typeof(RegistryDependencyHealthCheck)))
        {
            services.AddSingleton(provider =>
            {
                var options = provider.GetRequiredService<KaleidoClientOptions>();
                return new RegistryDependencyHealthCheck(options, provider.GetRequiredService<Kaleido.Transport.Client.Resilience.KaleidoDependencyState>(),
                    options.Targets.Count > 0 ? null : provider.GetRequiredService<ICentralRegistrySource>(),
                    options.Targets.Count > 0 ? provider.GetRequiredService<KaleidoLocalRegistryCacheState>() : null);
            });
            services.AddHealthChecks().Add(new HealthCheckRegistration(
                RegistryDependencyHealthCheck.Name,
                provider => provider.GetRequiredService<RegistryDependencyHealthCheck>(),
                failureStatus: HealthStatus.Unhealthy,
                tags: ["kaleido", "registry", "dependency"],
                timeout: TimeSpan.FromSeconds(2)));
        }

        return services;
    }
}

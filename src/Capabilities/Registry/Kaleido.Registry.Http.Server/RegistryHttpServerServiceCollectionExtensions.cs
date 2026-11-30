using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Http.Server;

/// <summary>Registers the Registry-specific ASP.NET Core read adapter beside the neutral Registry authority.</summary>
public static class RegistryHttpServerServiceCollectionExtensions
{
    /// <summary>Adds caller-filtered and unfiltered Registry reads for the HTTP listener.</summary>
    /// <param name="builder">The Kaleido builder after the authority and shared HTTP infrastructure are registered.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryHttpServer(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRegistryTransportPublicationValidator, HttpRegistryPublicationValidator>());
        builder.Services.TryAddScoped<KaleidoRegistryService>();
        builder.Services.TryAddScoped<IKaleidoRegistryService>(services => services.GetRequiredService<KaleidoRegistryService>());
        builder.Services.TryAddScoped<IKaleidoUnfilteredRegistry>(services => services.GetRequiredService<KaleidoRegistryService>());

        return builder;
    }

    /// <summary>Registers this service version's local HTTP catalog without joining the central Registry.</summary>
    /// <param name="builder">A capability host with its own configured identity and HTTP bindings.</param>
    /// <param name="readerPolicy">A host policy for app-only readers of the full local catalog; configuration overrides it.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddLocalRegistryHttpServer(this IKaleidoBuilder builder, string? readerPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configured = builder.Configuration["Kaleido:Registry:LocalReaderPolicy"] ?? readerPolicy;
        if (configured is not null && string.IsNullOrWhiteSpace(configured))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Kaleido:Registry:LocalReaderPolicy must name a host authorization policy when configured.");
        }

        builder.Services.TryAddSingleton(new KaleidoLocalRegistryReaderPolicy(configured));
        builder.Services.TryAddSingleton<KaleidoLocalRegistry>();
        builder.Services.TryAddSingleton(services => new KaleidoLocalRegistrySource(
            services.GetRequiredService<KaleidoLocalRegistry>().Capabilities(),
            services.GetRequiredService<KaleidoServiceOptions>(),
            services.GetRequiredService<TimeProvider>()));
        builder.Services.TryAddSingleton<IKaleidoRegistrySource>(services => services.GetRequiredService<KaleidoLocalRegistrySource>());
        return builder.AddRegistryHttpServer();
    }
}

internal sealed record KaleidoLocalRegistryReaderPolicy(string? Name);

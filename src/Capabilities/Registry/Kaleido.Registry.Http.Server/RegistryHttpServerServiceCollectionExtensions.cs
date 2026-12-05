using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Http.Server;

/// <summary>Registers the Registry-specific ASP.NET Core read adapter beside the neutral Registry authority.</summary>
public static class RegistryHttpServerServiceCollectionExtensions
{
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

        builder.AddLocalRegistry();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRegistryV1RouteContributor, HttpRegistryRouteContributor>());
        builder.Services.TryAddSingleton(new KaleidoLocalRegistryReaderPolicy(configured));
        builder.Services.TryAddSingleton(services => new KaleidoLocalRegistrySource(
            services.GetRequiredService<IRegistryV1DefinitionSource>(),
            services.GetRequiredService<IRegistryV1RouteSource>(),
            services.GetRequiredService<TimeProvider>()));
        return builder;
    }
}

internal sealed record KaleidoLocalRegistryReaderPolicy(string? Name);

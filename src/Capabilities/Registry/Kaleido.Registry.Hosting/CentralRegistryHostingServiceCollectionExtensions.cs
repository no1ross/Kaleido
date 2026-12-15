using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Hosting;

/// <summary>Registers the Registry-specific ASP.NET Core read adapter beside the neutral Registry authority.</summary>
public static class CentralRegistryHostingServiceCollectionExtensions
{
    /// <summary>Registers a standalone central Registry HTTP host; the host chooses its authority store separately.</summary>
    /// <param name="builder">A configured Registry authority builder.</param>
    /// <param name="registryOptions">Central Registry authority settings.</param>
    /// <param name="serverOptions">Neutral authorization settings.</param>
    /// <param name="httpOptions">Shared HTTP server settings.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddCentralRegistry(
        this IKaleidoBuilder builder,
        KaleidoRegistryOptions? registryOptions = null,
        KaleidoServerOptions? serverOptions = null,
        KaleidoHttpServerOptions? httpOptions = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Any(service => service.ServiceType == typeof(KaleidoHttpHostingRole))
            || builder.Services.Any(service => service.ServiceType == typeof(IKaleidoRegistrySource)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "A Kaleido HTTP host can register only one capability-service, central-participant or central-authority role.");
        }

        builder.Services.AddSingleton(new KaleidoHttpHostingRole(IsAuthority: true));
        return builder.AddServer(serverOptions).AddHttp(httpOptions).AddControlRegistry(registryOptions).AddRegistryHttpServer();
    }

    /// <summary>Adds caller-filtered and unfiltered Registry reads for the HTTP listener.</summary>
    /// <param name="builder">The Kaleido builder after the authority and shared HTTP infrastructure are registered.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddRegistryHttpServer(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddKeyedSingleton<Action<Microsoft.AspNetCore.Routing.IEndpointRouteBuilder>>(
            "Kaleido.CentralRegistry", (_, _) => endpoints => endpoints.MapKaleidoControlRegistry());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRegistryTransportPublicationValidator, HttpRegistryPublicationValidator>());
        builder.Services.TryAddScoped<KaleidoRegistryService>();
        builder.Services.TryAddScoped<IKaleidoRegistryService>(services => services.GetRequiredService<KaleidoRegistryService>());
        builder.Services.TryAddScoped<IKaleidoUnfilteredRegistry>(services => services.GetRequiredService<KaleidoRegistryService>());

        return builder;
    }
}

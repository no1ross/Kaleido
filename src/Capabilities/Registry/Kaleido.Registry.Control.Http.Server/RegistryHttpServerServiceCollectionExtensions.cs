using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Registry.Control.Http.Server;

/// <summary>Registers the Registry-specific ASP.NET Core read adapter beside the neutral Registry authority.</summary>
public static class RegistryHttpServerServiceCollectionExtensions
{
    /// <summary>Registers a standalone central Registry HTTP host; the host chooses its authority store separately.</summary>
    /// <param name="builder">A configured Registry authority builder.</param>
    /// <param name="serverOptions">Neutral authorization settings.</param>
    /// <param name="httpOptions">Shared HTTP server settings.</param>
    /// <param name="registryOptions">Central Registry authority settings.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddCentralRegistryHttpHosting(
        this IKaleidoBuilder builder,
        KaleidoServerOptions? serverOptions = null,
        KaleidoHttpServerOptions? httpOptions = null,
        KaleidoRegistryOptions? registryOptions = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddServer(serverOptions).AddHttp(httpOptions).AddControlRegistry(registryOptions).AddRegistryHttpServer();
    }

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
}
